using Pingra.Application.Alerts;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Application.Incidents;
using Pingra.Application.Monitors;
using Pingra.Application.Organizations;
using Pingra.Application.StatusPages;
using Pingra.Domain.Auditing;
using Pingra.Domain.Alerts;
using Pingra.Domain.Common;
using Pingra.Domain.Incidents;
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

    [Theory]
    [InlineData("https://example.com/other?x=1")]
    [InlineData("HTTPS://EXAMPLE.COM:443/")]
    public async Task The_same_origin_keeps_secrets(string url)
    {
        var id = (await _world.Create().ExecuteAsync(Valid(new MonitorHeaderInput("X", "hidden", true)), Ct)).Id;
        var before = _world.Monitors[0].FindHeader("X")!.SecretValue;

        await _world.Update().ExecuteAsync(id, new UpdateMonitorInput { Url = url }, Ct);
        await _world.Update().ExecuteAsync(id, new UpdateMonitorInput { Url = url, Headers = Headers("X", null) }, Ct);

        Assert.Equal(before, _world.Monitors[0].FindHeader("X")!.SecretValue);
    }

    [Theory]
    [InlineData("http://example.com/", true)]
    [InlineData("https://evil.example/", true)]
    [InlineData("https://example.com:8443/", true)]
    [InlineData("http://example.com/", false)]
    [InlineData("https://evil.example/", false)]
    [InlineData("https://example.com:8443/", false)]
    public async Task A_new_origin_without_the_secret_is_refused_and_changes_nothing(string url, bool sendsHeaders)
    {
        var created = await _world.Create().ExecuteAsync(
            Valid(new MonitorHeaderInput("Accept", "x", false), new MonitorHeaderInput("X", "hidden", true)), Ct);
        var input = new UpdateMonitorInput { Url = url };
        if (sendsHeaders)
        {
            input = input with
            {
                Headers = new(true, [new MonitorHeaderInput("Accept", "x", false), new MonitorHeaderInput("X", null, true)]),
            };
        }

        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Update().ExecuteAsync(created.Id, input, Ct));

        var field = Assert.Single(error.Errors);
        Assert.Equal(("headers[1].value", ErrorCodes.SecretHeaderValueRequired), (field.Field, field.Code));
        Assert.Equal("https://example.com/", _world.Monitors[0].Url.Value);
        Assert.NotNull(_world.Monitors[0].FindHeader("X")!.SecretValue);
        Assert.Single(_world.Audit);
    }

    [Fact]
    public async Task A_new_origin_takes_the_value_that_was_entered_again()
    {
        var id = (await _world.Create().ExecuteAsync(Valid(new MonitorHeaderInput("X", "hidden", true)), Ct)).Id;
        var before = _world.Monitors[0].FindHeader("X")!.SecretValue;

        await _world.Update().ExecuteAsync(
            id, new UpdateMonitorInput { Url = "https://example.org/", Headers = Headers("X", "again") }, Ct);

        Assert.Equal("https://example.org/", _world.Monitors[0].Url.Value);
        var after = _world.Monitors[0].FindHeader("X")!.SecretValue!;
        Assert.NotEqual(before, after);
        Assert.Equal("again", new FakeSecretProtector().Unprotect(after));
    }

    [Fact]
    public async Task A_new_origin_is_free_without_secrets_or_when_they_are_removed()
    {
        var id = (await _world.Create().ExecuteAsync(Valid(new MonitorHeaderInput("X", "hidden", true)), Ct)).Id;
        await _world.Update().ExecuteAsync(
            id, new UpdateMonitorInput { Url = "https://example.org/", Headers = new(true, []) }, Ct);
        await _world.Update().ExecuteAsync(id, new UpdateMonitorInput { Url = "https://example.net/" }, Ct);

        Assert.Empty(_world.Monitors[0].Headers);
        Assert.Equal("https://example.net/", _world.Monitors[0].Url.Value);
    }

    [Fact]
    public async Task No_result_of_a_use_case_contains_a_secret()
    {
        var created = await _world.Create().ExecuteAsync(Valid(new MonitorHeaderInput("X", "hidden", true)), Ct);
        var results = new[]
        {
            created,
            await new GetMonitor(_world, new MonitorPresenter(_world)).ExecuteAsync(created.Id, Ct),
            await _world.Update().ExecuteAsync(created.Id, new UpdateMonitorInput { Name = "New" }, Ct),
            await _world.Pause().ExecuteAsync(created.Id, Ct),
            await _world.Resume().ExecuteAsync(created.Id, Ct),
        };
        Assert.All(results, r => Assert.Null(Assert.Single(r.Headers).Value));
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

    private async Task<string> RefusalAsync(Guid id, UpdateMonitorInput input)
    {
        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Update().ExecuteAsync(id, input, Ct));
        return string.Join(';', error.Errors.Select(e => $"{e.Field}:{e.Code}"));
    }

    [Fact]
    public async Task Head_with_an_expected_text_is_refused_in_every_way_it_can_arise()
    {
        const string Refused = "bodyContains:body_contains_not_allowed_for_head";
        var create = await Assert.ThrowsAsync<DomainException>(
            () => _world.Create().ExecuteAsync(Valid() with { Method = "HEAD", BodyContains = "ok" }, Ct));
        Assert.Equal(Refused, string.Join(';', create.Errors.Select(e => $"{e.Field}:{e.Code}")));

        var get = (await _world.Create().ExecuteAsync(Valid() with { BodyContains = "ok" }, Ct)).Id;
        Assert.Equal(Refused, await RefusalAsync(get, new UpdateMonitorInput { Method = "HEAD" }));
        Assert.Equal(Refused, await RefusalAsync(get, new UpdateMonitorInput { Method = "HEAD", BodyContains = "x" }));

        var head = (await _world.Create().ExecuteAsync(Valid() with { Method = "HEAD" }, Ct)).Id;
        Assert.Equal(Refused, await RefusalAsync(head, new UpdateMonitorInput { BodyContains = "x" }));

        var both = await _world.Update().ExecuteAsync(get, new UpdateMonitorInput { Method = "HEAD", BodyContains = new(true, null) }, Ct);
        Assert.Equal(("HEAD", (string?)null), (both.Method, both.BodyContains));
        var back = await _world.Update().ExecuteAsync(head, new UpdateMonitorInput { Method = "GET", BodyContains = "x" }, Ct);
        Assert.Equal(("GET", "x"), (back.Method, back.BodyContains));
    }

    [Fact]
    public async Task A_row_from_before_the_rule_stays_readable_and_can_be_renamed_and_repaired()
    {
        var id = (await _world.Create().ExecuteAsync(Valid() with { Method = "HEAD" }, Ct)).Id;
        typeof(Monitor).GetProperty(nameof(Monitor.BodyContains))!.SetValue(_world.Monitors[0], "old");

        Assert.Equal("old", (await new GetMonitor(_world, new MonitorPresenter(_world)).ExecuteAsync(id, Ct)).BodyContains);
        Assert.Equal("New", (await _world.Update().ExecuteAsync(id, new UpdateMonitorInput { Name = "New" }, Ct)).Name);
        Assert.Null((await _world.Update().ExecuteAsync(id, new UpdateMonitorInput { BodyContains = new(true, null) }, Ct)).BodyContains);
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
    public async Task A_pause_tells_the_status_pages_of_the_organization_once()
    {
        var id = (await _world.Create().ExecuteAsync(Valid(), Ct)).Id;

        await _world.Pause().ExecuteAsync(id, Ct);
        await _world.Pause().ExecuteAsync(id, Ct);

        Assert.Equal([_world.OrganizationId], _world.StatusPageSignals);
    }

    [Fact]
    public async Task Unknown_monitors_are_not_found()
    {
        var id = Guid.CreateVersion7();
        Func<Task>[] calls =
        [
            () => new GetMonitor(_world, new MonitorPresenter(_world)).ExecuteAsync(id, Ct),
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
    private sealed class World : IMonitors, IPlans, IOrganizations, IUnitOfWork, IAuditLog, ICurrentUser, IMonitorLock, IIncidents, IAlertOutbox, IAlertAudience, ICurrentApiKey,
        IStatusPageChanges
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
            _trail = new AuditTrail(this, this, this, Clock);
            _mutation = new OrganizationMutation(this, _tenant, this, this, this);
        }

        public ManualClock Clock { get; } = new();

        public List<Monitor> Monitors { get; } = [];

        public List<AuditLogEntry> Audit { get; } = [];

        public List<string> Steps { get; } = [];

        public Guid? Id { get; private set; }

        public ApiKeyCaller? Caller { get; set; }

        public Guid OrganizationId => _organization.Id;

        public List<Guid> StatusPageSignals { get; } = [];

        Task IStatusPageChanges.OrganizationChangedAsync(Guid organizationId, CancellationToken ct)
        {
            StatusPageSignals.Add(organizationId);
            return Task.CompletedTask;
        }

        public string? NormalizedEmail => null;

        public CreateMonitor Create() => new(new MonitorCreation(Signed(_mutation), this, this, _reader, _trail, Clock));

        public UpdateMonitor Update() => new(Signed(_mutation), this, this, _reader, _trail, new MonitorPresenter(this), Clock);

        public PauseMonitor Pause() => new(
            Signed(_mutation), this, this, new IncidentTracker(this, new AlertEnqueuer(this, this)), this, _trail, new MonitorPresenter(this), Clock);

        public ResumeMonitor Resume() => new(Signed(_mutation), this, _trail, new MonitorPresenter(this), Clock);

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

        Task<bool> IMonitorLock.LockAsync(Guid monitorId, CancellationToken ct) => Task.FromResult(Monitors.Exists(m => m.Id == monitorId));

        void IIncidents.Add(Incident incident) => throw new NotSupportedException();

        Task<Incident?> IIncidents.FindOpenAsync(Guid monitorId, CancellationToken ct) => Task.FromResult<Incident?>(null);

        void IAlertOutbox.Add(AlertDelivery delivery) => throw new NotSupportedException();

        public Task RetireChannelAsync(Guid channelId, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAllAsync(CancellationToken ct) => throw new NotSupportedException();

        Task<IReadOnlyList<Guid>> IAlertAudience.FindChannelsAsync(Guid monitorId, Guid incidentId, AlertEvent alertEvent, CancellationToken ct) =>
            throw new NotSupportedException();

        Task<IReadOnlyList<Guid>> IAlertAudience.FindManagersAsync(CancellationToken ct) => throw new NotSupportedException();

        Task<OrganizationLabel> IAlertAudience.DescribeOrganizationAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
