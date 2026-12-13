using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Application.Security;
using Pingra.Application.StatusPages;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure;
using Pingra.Infrastructure.Alerts;
using Pingra.Infrastructure.Checks;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Worker;
using Pingra.Worker.Alerts;
using Pingra.Worker.Checks;

namespace Pingra.Integration.Tests.Worker;

/// <summary>Answers at once, or what the test says. Counts what runs at the same time.</summary>
public sealed class ScriptedExecutor : ICheckExecutor
{
    private int _running;

    public ConcurrentQueue<CheckRequest> Requests { get; } = new();

    public int MaxParallel { get; private set; }

    public Func<CheckRequest, CancellationToken, Task<CheckExchange>> Answer { get; set; } = (_, _) => Task.FromResult(Ok);

    public static CheckExchange Ok { get; } = CheckExchange.Answered(new CheckObservation(200, 5, null));

    public async Task<CheckExchange> ExecuteAsync(CheckRequest request, CancellationToken ct)
    {
        Requests.Enqueue(request);
        lock (Requests)
        {
            MaxParallel = Math.Max(MaxParallel, ++_running);
        }

        try
        {
            return await Answer(request, ct);
        }
        finally
        {
            lock (Requests)
            {
                _running--;
            }
        }
    }
}

/// <summary>Records which organizations were signalled, and can look at the database at that moment.</summary>
public sealed class RecordingStatusPageChanges : IStatusPageChanges
{
    private readonly ConcurrentQueue<Guid> _organizations = new();

    public Func<Guid, Task>? Observe { get; set; }

    public IReadOnlyCollection<Guid> Organizations => _organizations;

    public async Task OrganizationChangedAsync(Guid organizationId, CancellationToken ct)
    {
        _organizations.Enqueue(organizationId);
        if (Observe is { } observe)
        {
            await observe(organizationId);
        }
    }
}

public sealed class NoJitter : IJitterSource
{
    public double Next() => 0;
}

/// <summary>One worker process: its own services and identity on a shared database.</summary>
public sealed class WorkerNode : IAsyncDisposable
{
    /// <summary>Without a scripted executor the real one is used.</summary>
    public WorkerNode(
        string database,
        TimeProvider time,
        ScriptedExecutor? executor,
        Dictionary<string, string?>? settings = null,
        ISecretProtector? protector = null,
        bool openGate = true,
        Action<IServiceCollection>? configure = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = PostgresFixture.AppConnectionString(database), // under row level security (ADR 0020)
                ["Database:MigrationConnectionString"] = database,
                ["Checks:PollInterval"] = "00:00:00.050",
                ["Checks:ShutdownGracePeriod"] = "00:00:02",
                ["Alerts:PollInterval"] = "00:00:00.050",
                ["Alerts:ShutdownGracePeriod"] = "00:00:02",
                ["Email:Host"] = "mail.invalid",
                ["Email:FromAddress"] = "no-reply@pingra.localhost",
            })
            .AddInMemoryCollection(settings ?? [])
            .Build();
        var services = new ServiceCollection();
        services.AddPingraWorker(configuration);
        services.AddPingraPersistence(configuration);
        services.AddPingraChecks(configuration);
        services.AddPingraCheckStores();
        services.AddPingraAlertStores();
        services.AddPingraAlertSending(configuration);
        services.AddPingraAnalytics();
        services.AddSingleton(time);
        if (executor is not null)
        {
            services.AddSingleton<ICheckExecutor>(executor);
        }

        services.AddSingleton<IStatusPageChanges>(StatusPages);
        configure?.Invoke(services);
        services.AddSingleton<IJitterSource, NoJitter>();
        services.AddSingleton(protector ?? new FakeSecretProtector());
        services.AddFakeLogging();
        Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        if (openGate)
        {
            Services.GetRequiredService<SchemaGate>().Open();
        }
    }

    public ServiceProvider Services { get; }

    public RecordingStatusPageChanges StatusPages { get; } = new();

    public string Id => Services.GetRequiredService<WorkerIdentity>().Id;

    public SchemaGateService GateKeeper => Services.GetServices<IHostedService>().OfType<SchemaGateService>().Single();

    public CheckRunnerService Runner => Services.GetServices<IHostedService>().OfType<CheckRunnerService>().Single();

    public AlertDispatcherService Dispatcher => Services.GetServices<IHostedService>().OfType<AlertDispatcherService>().Single();

    public FakeLogCollector Logs => Services.GetFakeLogCollector();

    public ValueTask DisposeAsync() => Services.DisposeAsync();
}

/// <summary>A migrated throwaway database with one organization.</summary>
public abstract class CheckEngineTest(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly List<WorkerNode> _nodes = [];

    private FakeTimeProvider? _fakeClock;

    protected ShiftedTimeProvider Time { get; } = new();

    protected ScriptedExecutor Executor { get; } = new();

    protected string Database { get; private set; } = string.Empty;

    protected Guid OrganizationId { get; private set; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected DateTimeOffset Now => Clock.GetUtcNow();

    /// <summary>The real clock shifted by <see cref="Time"/>, or a fake one after <see cref="UseFakeClock"/>.</summary>
    private TimeProvider Clock => _fakeClock ?? (TimeProvider)Time;

    /// <summary>
    /// From now on <see cref="Now"/> and every new node read a clock that only the test moves. For rules that depend on hour
    /// or day boundaries: with the real clock they would depend on the minute the test runs in.
    /// </summary>
    protected FakeTimeProvider UseFakeClock(DateTimeOffset start) => _fakeClock = new FakeTimeProvider(start);

    public async ValueTask InitializeAsync()
    {
        Database = await postgres.NewTestDatabaseAsync(Ct);
        await NewNode().Services.MigratePingraDatabaseAsync();
        OrganizationId = await NewOrganizationAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var node in _nodes)
        {
            await node.DisposeAsync();
        }

        NpgsqlConnection.ClearPool(new NpgsqlConnection(Database));
        GC.SuppressFinalize(this);
    }

    protected WorkerNode NewNode(
        Dictionary<string, string?>? settings = null, ISecretProtector? protector = null, Action<IServiceCollection>? configure = null)
    {
        var node = new WorkerNode(Database, Clock, Executor, settings, protector, configure: configure);
        _nodes.Add(node);
        return node;
    }

    protected async Task<object?> SqlAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteScalarAsync(Ct);
    }

    protected async Task<long> CountAsync(string condition) => (long)(await SqlAsync($"SELECT count(*) FROM {condition}"))!;

    protected async Task<Guid> NewOrganizationAsync()
    {
        var id = Guid.CreateVersion7();
        await SqlAsync(
            "INSERT INTO organizations (id, name, slug, plan_id, created_at) VALUES (@id, 'Org', @slug, @plan, now())",
            ("id", id), ("slug", $"org-{id:N}"), ("plan", Plan.ProId));
        return id;
    }

    /// <summary>Runs in a scope of the organization, like a request.</summary>
    protected async Task<T> InTenantAsync<T>(Guid organizationId, Func<PingraDbContext, Task<T>> work)
    {
        await using var scope = _nodes[0].Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(organizationId, OrganizationRole.Owner);
        return await work(scope.ServiceProvider.GetRequiredService<PingraDbContext>());
    }

    /// <summary>Due "ago" before now.</summary>
    protected Task<Guid> NewMonitorAsync(
        double ago = 1, string path = "", int failures = 3, int timeout = 10, Guid? organization = null, params MonitorHeader[] headers) =>
        InTenantAsync(organization ?? OrganizationId, async db =>
        {
            var monitor = Monitor.Create(
                MonitorName.FromStorage("M"),
                MonitorTarget.Create(MonitorUrl.FromStorage($"https://example.com/{path}"), MonitorMethod.GET, null, [])!,
                MonitorSchedule.Create(CheckInterval.FromStorage(300), timeout, [])!,
                MonitorExpectations.Create(ExpectedStatus.Default, null, null, failures, 2, [])!,
                headers,
                Now.AddSeconds(-ago));
            db.Monitors.Add(monitor);
            await db.SaveChangesAsync(Ct);
            return monitor.Id;
        });

    /// <summary>Changes a monitor like a user does, in a transaction of its own.</summary>
    protected Task<int> EditAsync(Guid id, Action<Monitor> change) => InTenantAsync(OrganizationId, async db =>
    {
        change(db.Monitors.Single(m => m.Id == id));
        return await db.SaveChangesAsync(Ct);
    });

    protected Task<Monitor> ReadAsync(Guid id, Guid? organization = null) =>
        InTenantAsync(organization ?? OrganizationId, db => Task.FromResult(db.Monitors.Single(m => m.Id == id)));

    protected async Task<IReadOnlyList<ClaimedMonitor>> ClaimAsync(WorkerNode node, int limit = 100)
    {
        await using var scope = node.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMonitorLeases>().ClaimAsync(node.Id, limit, Now, Ct);
    }

    protected async Task<CheckCompletion> CompleteAsync(
        WorkerNode node, Guid id, CheckOutcome outcome, int? version = null, Guid? organization = null, string? worker = null)
    {
        await using var scope = node.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().EnterAsSystem(organization ?? OrganizationId);
        version ??= (int)(await SqlAsync("SELECT settings_version FROM monitors WHERE id = @id", ("id", id)) ?? 0);
        return await scope.ServiceProvider.GetRequiredService<CompleteCheck>().ExecuteAsync(id, version.Value, worker ?? node.Id, outcome, Ct);
    }

    protected static CheckOutcome Success { get; } = CheckOutcome.From(new CheckObservation(200, 12, null), null);

    protected static CheckOutcome Failure { get; } = CheckOutcome.Failed(new CheckFailure(CheckErrorType.Timeout, "No answer."));

    protected static async Task WaitAsync(Func<Task<bool>> condition, string what)
    {
        // Short, so that a bug does not make a run last minutes.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(20, Ct);
        }

        throw new TimeoutException(what);
    }

    protected Task WaitForResultsAsync(int count) =>
        WaitAsync(async () => await CountAsync("check_results") >= count, $"{count} results did not arrive");
}
