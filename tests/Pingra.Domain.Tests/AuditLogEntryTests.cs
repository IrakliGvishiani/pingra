using Pingra.Domain.Auditing;

namespace Pingra.Domain.Tests;

public sealed class AuditLogEntryTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_entry_names_the_user_who_acted()
    {
        var user = Guid.NewGuid();
        var entry = AuditLogEntry.Create(AuditActor.User(user), "monitor.created", "monitor", Guid.NewGuid(), null, _now);
        Assert.Equal((user, (Guid?)null), (entry.UserId, entry.ApiKeyId));
    }

    [Fact]
    public void An_entry_names_the_api_key_that_acted()
    {
        var key = Guid.NewGuid();
        var entry = AuditLogEntry.Create(AuditActor.ApiKey(key), "monitor.created", "monitor", Guid.NewGuid(), null, _now);
        Assert.Equal(((Guid?)null, key), (entry.UserId, entry.ApiKeyId));
    }

    [Fact]
    public void An_actor_needs_an_id()
    {
        Assert.ThrowsAny<ArgumentException>(() => AuditActor.User(Guid.Empty));
        Assert.ThrowsAny<ArgumentException>(() => AuditActor.ApiKey(Guid.Empty));
    }
}
