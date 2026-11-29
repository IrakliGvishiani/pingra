using Pingra.Domain.Auth;

namespace Pingra.Domain.Tests;

public sealed class RefreshTokenTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan _absolute = TimeSpan.FromDays(30);

    private static RefreshToken Start() => RefreshToken.StartFamily(Guid.NewGuid(), "h0", _t0, _absolute, "ip", "agent");

    private static RefreshToken Next(RefreshToken token, int seconds) =>
        token.IssueNext($"h{Guid.NewGuid()}", _t0.AddSeconds(seconds), _absolute, null, null);

    private static RefreshDecision Evaluate(RefreshToken token, double seconds, RefreshToken[]? successors = null, RefreshToken[]? siblings = null) =>
        token.Evaluate(successors ?? [], siblings ?? [], _t0.AddSeconds(seconds), _absolute);

    [Fact]
    public void An_unused_token_rotates_and_links_to_its_successor()
    {
        var first = Start();
        Assert.Equal(RefreshDecision.Rotate, Evaluate(first, 60));

        var next = Next(first, 60);

        Assert.Equal(_t0.AddSeconds(60), first.UsedAt);
        Assert.Equal(next.Id, first.ReplacedBy);
        Assert.Equal(first.Id, next.PreviousId);
        Assert.Equal(first.FamilyId, next.FamilyId);
        Assert.Equal(_t0.AddSeconds(60) + RefreshToken.Lifetime, next.ExpiresAt);
    }

    [Theory]
    [InlineData(0, RefreshDecision.RotateWithinGrace)]
    [InlineData(10, RefreshDecision.RotateWithinGrace)]
    [InlineData(10.001, RefreshDecision.RevokeFamily)]
    [InlineData(3600, RefreshDecision.RevokeFamily)]
    public void A_used_token_is_accepted_only_within_the_grace_window(double secondsAfterUse, RefreshDecision expected)
    {
        var first = Start();
        var next = Next(first, 100);
        Assert.Equal(expected, Evaluate(first, 100 + secondsAfterUse, [next]));
    }

    [Fact]
    public void Grace_does_not_extend_itself()
    {
        var first = Start();
        var a = Next(first, 0);
        var b = Next(first, 8);

        Assert.Equal(_t0, first.UsedAt);
        Assert.Equal(a.Id, first.ReplacedBy);
        Assert.Equal(RefreshDecision.RevokeFamily, Evaluate(first, 11, [a, b]));
    }

    [Fact]
    public void Grace_is_only_for_the_immediately_previous_token()
    {
        var first = Start();
        var second = Next(first, 0);
        _ = Next(second, 2);
        Assert.Equal(RefreshDecision.RevokeFamily, Evaluate(first, 3, [second]));
    }

    [Fact]
    public void Two_branches_that_both_stay_in_use_revoke_the_family()
    {
        var first = Start();
        var tab = Next(first, 0);
        var thief = Next(first, 5);
        _ = Next(tab, 900);

        Assert.Equal(RefreshDecision.Rotate, Evaluate(thief, 905, siblings: [tab]));
        Assert.Equal(RefreshDecision.RevokeFamily, Evaluate(thief, 1000, siblings: [tab]));
    }

    [Fact]
    public void The_branch_kept_by_the_browser_continues_when_the_other_one_is_never_used()
    {
        var first = Start();
        var a = Next(first, 0);
        var b = Next(first, 1);
        Assert.Equal(RefreshDecision.Rotate, Evaluate(b, 5000, siblings: [a]));
    }

    [Fact]
    public void An_expired_token_is_rejected_at_the_exact_expiry()
    {
        var token = Start();
        var lifetime = RefreshToken.Lifetime.TotalSeconds;
        Assert.Equal(RefreshDecision.Rotate, Evaluate(token, lifetime - 1));
        Assert.Equal(RefreshDecision.Reject, Evaluate(token, lifetime));
    }

    [Fact]
    public void A_family_ends_at_the_absolute_lifetime_however_often_it_rotates()
    {
        var token = Start();
        for (var day = 5; day < 30; day += 5)
        {
            token = token.IssueNext($"h{day}", _t0.AddDays(day), _absolute, null, null);
            Assert.Equal(_t0, token.FamilyCreatedAt);
        }

        Assert.Equal(_t0.AddDays(30), token.ExpiresAt);
        Assert.Equal(RefreshDecision.Rotate, token.Evaluate([], [], _t0.AddDays(30).AddTicks(-1), _absolute));
        Assert.Equal(RefreshDecision.Reject, token.Evaluate([], [], _t0.AddDays(30), _absolute));
    }

    [Fact]
    public void Shortening_the_absolute_lifetime_applies_to_existing_families()
    {
        Assert.Equal(RefreshDecision.Reject, Start().Evaluate([], [], _t0.AddDays(2), TimeSpan.FromDays(1)));
    }

    [Fact]
    public void A_long_user_agent_is_truncated()
    {
        var token = RefreshToken.StartFamily(Guid.NewGuid(), "h", _t0, _absolute, null, new string('x', 5000));
        Assert.Equal(RefreshToken.UserAgentMaxLength, token.UserAgent!.Length);
    }
}
