using Pingra.Application.Common;
using Pingra.Application.Monitors;
using Pingra.Application.Organizations;
using Pingra.Domain.Auditing;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Application.Tests;

public sealed class MonitorUseCaseTests
{
    private readonly World _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateMonitorInput Valid(params MonitorHeaderInput[] headers) =>
        new("API", "https://example.com/", IntervalSeconds: 300, Headers: headers);

    [Fact]
    public async Task Creating_stores_the_monitor_and_records_it_without_values()
    {
        var dto = await _world.Create().ExecuteAsync(Valid(new MonitorHeaderInput("X", "hidden", true)), Ct);

        Assert.Equal(dto.Id, Assert.Single(_world.Monitors).Id);
        var entry = Assert.Single(_world.Audit);
        Assert.Equal(("monitor.created", (string?)null), (entry.Action, entry.Details));
        Assert.Null(Assert.Single(dto.Headers).Value);
    }

    [Fact]
    public async Task The_limit_is_checked_inside_the_transaction_after_the_lock()
    {
        await _world.Create().ExecuteAsync(Valid(), Ct);
        Assert.Equal(["begin", "lock", "count", "commit"], _world.Steps);
    }

    [Fact]
    public async Task At_the_limit_nothing_is_stored_or_recorded()
    {
        for (var i = 0; i < 5; i++)
        {
            await _world.Create().ExecuteAsync(Valid(), Ct);
        }

        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Create().ExecuteAsync(Valid(), Ct));

        Assert.Equal((ErrorKind.Forbidden, ErrorCodes.PlanLimitReached), (error.Kind, error.Code));
        Assert.Equal((5, 5), ((int)error.Extensions["limit"], (int)error.Extensions["usage"]));
        Assert.Equal((5, 5), (_world.Monitors.Count, _world.Audit.Count));
    }

    [Fact]
    public async Task A_viewer_is_refused_before_anything_is_read()
    {
        _world.Demote();
        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Create().ExecuteAsync(Valid(), Ct));
        Assert.Equal(ErrorKind.Forbidden, error.Kind);
        Assert.Equal(["begin", "lock"], _world.Steps);
    }

    [Fact]
    public async Task A_kept_secret_is_not_encrypted_again()
    {
        var id = (await _world.Create().ExecuteAsync(Valid(new MonitorHeaderInput("X", "hidden", true)), Ct)).Id;
        var before = _world.Monitors[0].FindHeader("X")!.SecretValue;

        await _world.Update().ExecuteAsync(id, new UpdateMonitorInput { Headers = Headers("X", null) }, Ct);

        Assert.Equal(before, _world.Monitors[0].FindHeader("X")!.SecretValue);
    }

    [Fact]
    public async Task An_invalid_update_changes_and_records_nothing()
    {
        var id = (await _world.Create().ExecuteAsync(Valid(), Ct)).Id;

        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Update().ExecuteAsync(
            id, new UpdateMonitorInput { Name = "New", Headers = Headers("X", null) }, Ct));

        Assert.Equal(("headers[0].value", ErrorCodes.SecretHeaderValueRequired), (error.Errors[0].Field, error.Errors[0].Code));
        Assert.Equal("API", _world.Monitors[0].Name.Value);
        Assert.Single(_world.Audit);
    }

    [Fact]
    public async Task An_empty_update_changes_and_records_nothing()
    {
        var created = await _world.Create().ExecuteAsync(Valid(), Ct);
        _world.Clock.Now += TimeSpan.FromMinutes(1);

        var updated = await _world.Update().ExecuteAsync(created.Id, new UpdateMonitorInput(), Ct);

        Assert.Equal(created.UpdatedAt, updated.UpdatedAt);
        Assert.Single(_world.Audit);
    }

    [Fact]
    public async Task Pause_resume_and_delete_record_only_real_changes()
    {
        var id = (await _world.Create().ExecuteAsync(Valid(), Ct)).Id;
        await _world.Pause().ExecuteAsync(id, Ct);
        await _world.Pause().ExecuteAsync(id, Ct);
        await _world.Resume().ExecuteAsync(id, Ct);
        await _world.Resume().ExecuteAsync(id, Ct);
        await _world.Delete().ExecuteAsync(id, Ct);

        Assert.Equal(
            ["monitor.created", "monitor.paused", "monitor.resumed", "monitor.deleted"], _world.Audit.Select(a => a.Action));
        Assert.Empty(_world.Monitors);
    }

    [Fact]
    public async Task Unknown_monitors_are_not_found()
    {
        var id = Guid.CreateVersion7();
        Func<Task>[] calls =
        [
            () => new GetMonitor(_world).ExecuteAsync(id, Ct),
            () => _world.Update().ExecuteAsync(id, new UpdateMonitorInput(), Ct),
            () => _world.Pause().ExecuteAsync(id, Ct),
            () => _world.Resume().ExecuteAsync(id, Ct),
            () => _world.Delete().ExecuteAsync(id, Ct),
        ];
        foreach (var call in calls)
        {
            var error = await Assert.ThrowsAsync<DomainException>(call);
            Assert.Equal((ErrorKind.NotFound, ErrorCodes.MonitorNotFound), (error.Kind, error.Code));
        }
    }

    [Fact]
    public void Inputs_do_not_print_values()
    {
        var header = new MonitorHeaderInput("X", "leak", true);
        Assert.All(
            new object[] { header, Valid(header) with { Body = "leak" }, new UpdateMonitorInput { Body = "leak" } },
            o => Assert.DoesNotContain("leak", o.ToString(), StringComparison.Ordinal));
    }

    private static Optional<IReadOnlyList<MonitorHeaderInput?>> Headers(string name, string? value) =>
        new(true, [new MonitorHeaderInput(name, value, true)]);

    /// <summary>One organization on the Free plan with its owner, kept in memory.</summary>
    private sealed class World : IMonitors, IPlans, IOrganizations, IUnitOfWork, IAuditLog, ICurrentUser
    {
        private readonly Guid _userId = Guid.CreateVersion7();
        private readonly CurrentTenant _tenant = new();
        private readonly Organization _organization;
        private readonly AuditTrail _trail;
        private readonly OrganizationMutation _mutation;
        private readonly MonitorInputReader _reader = new(new FakeSecretProtector());

        public World()
        {
            _organization = Organization.Create("Org", "org-1", Plan.FreeId, _userId, Clock.Now);
            _tenant.Enter(_organization.Id, OrganizationRole.Owner);
            _trail = new AuditTrail(this, this, Clock);
            _mutation = new OrganizationMutation(this, _tenant, this, this);
        }

        public ManualClock Clock { get; } = new();

        public List<Monitor> Monitors { get; } = [];

        public List<AuditLogEntry> Audit { get; } = [];

        public List<string> Steps { get; } = [];

        public Guid? Id { get; private set; }

        public string? NormalizedEmail => null;

        public CreateMonitor Create() => new(Signed(_mutation), this, this, _reader, _trail, Clock);

        public UpdateMonitor Update() => new(Signed(_mutation), this, this, _reader, _trail, Clock);

        public PauseMonitor Pause() => new(Signed(_mutation), this, _trail, Clock);

        public ResumeMonitor Resume() => new(Signed(_mutation), this, _trail, Clock);

        public DeleteMonitor Delete() => new(Signed(_mutation), this, _trail);

        /// <summary>From now on the caller is a Viewer.</summary>
        public void Demote()
        {
            Id = Guid.CreateVersion7();
            _organization.AddMember(Id.Value, OrganizationRole.Viewer, Clock.Now);
        }

        private OrganizationMutation Signed(OrganizationMutation mutation)
        {
            Id ??= _userId;
            return mutation;
        }

        void IMonitors.Add(Monitor monitor) => Monitors.Add(monitor);

        void IMonitors.Remove(Monitor monitor) => Monitors.Remove(monitor);

        Task<Monitor?> IMonitors.FindAsync(Guid id, CancellationToken ct) => Task.FromResult(Monitors.Find(m => m.Id == id));

        Task<int> IMonitors.CountAsync(CancellationToken ct)
        {
            Steps.Add("count");
            return Task.FromResult(Monitors.Count);
        }

        Task<Plan> IPlans.GetAsync(Guid planId, CancellationToken ct) => Task.FromResult(Plan.Seed.Single(p => p.Id == planId));

        void IOrganizations.Add(Organization organization) => throw new NotSupportedException();

        void IOrganizations.Remove(Organization organization) => throw new NotSupportedException();

        Task<Organization?> IOrganizations.LoadForUpdateAsync(Guid organizationId, CancellationToken ct)
        {
            Steps.Add("lock");
            return Task.FromResult<Organization?>(_organization);
        }

        async Task<T> IUnitOfWork.InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
        {
            Steps.Add("begin");
            var result = await work();
            Steps.Add("commit");
            return result;
        }

        Task IUnitOfWork.SaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        void IAuditLog.Add(AuditLogEntry entry) => Audit.Add(entry);
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
