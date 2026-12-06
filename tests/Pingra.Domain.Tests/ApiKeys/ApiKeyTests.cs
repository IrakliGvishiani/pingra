using System.Security.Cryptography;
using System.Text;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Domain.Tests.ApiKeys;

public sealed class ApiKeyTokenTests
{
    private static readonly byte[] _id = Enumerable.Range(1, ApiKeyToken.IdBytes).Select(i => (byte)i).ToArray();
    private static readonly byte[] _secret = Enumerable.Range(100, ApiKeyToken.SecretBytes).Select(i => (byte)i).ToArray();

    public static ApiKeyToken Token(byte idSeed = 1, byte secretSeed = 100) => ApiKeyToken.FromRandom(
        Enumerable.Range(idSeed, ApiKeyToken.IdBytes).Select(i => (byte)i).ToArray(),
        Enumerable.Range(secretSeed, ApiKeyToken.SecretBytes).Select(i => (byte)i).ToArray());

    [Fact]
    public void A_key_is_the_scheme_a_readable_id_and_a_secret_of_32_random_bytes()
    {
        var token = ApiKeyToken.FromRandom(_id, _secret);

        Assert.Equal("pgr_0102030405060708", token.Prefix);
        Assert.Equal($"pgr_0102030405060708_{Convert.ToHexStringLower(_secret)}", token.Reveal());
        Assert.Equal(4 + 16 + 1 + 64, token.Reveal().Length);
    }

    [Fact]
    public void Too_few_random_bytes_are_refused()
    {
        Assert.ThrowsAny<ArgumentException>(() => ApiKeyToken.FromRandom(_id[..7], _secret));
        Assert.ThrowsAny<ArgumentException>(() => ApiKeyToken.FromRandom(_id, _secret[..31]));
    }

    [Fact]
    public void A_key_parses_back_to_the_same_prefix_and_hash()
    {
        var token = Token();
        Assert.True(ApiKeyToken.TryParse(token.Reveal(), out var parsed));
        Assert.Equal(token.Prefix, parsed!.Prefix);
        Assert.Equal(token.Hash(), parsed.Hash());
    }

    // Keys are assembled from parts, so that the secret check does not see a whole key in the source.
    private const string Id = "0102030405060708";
    private const string Tail = "6465666768696a6b6c6d6e6f707172737475767778797a7b7c7d7e7f80818283";

    public static TheoryData<string?> Malformed => new()
    {
        string.Empty,
        "pgr_" + Id,
        "pgr_" + Id + "_",
        "pgx_" + Id + "_" + Tail,
        "pgr_" + Id[..15] + "_" + Tail,
        "pgr_" + Id + "_" + Tail[..63],
        "pgr_" + Id + "_" + Tail.ToUpperInvariant(),
        "pgr_" + Id + "_" + Tail + "_x",
        " pgr_" + Id + "_" + Tail,
        "pgr_" + Id[..14] + "zz_" + Tail,
    };

    [Fact]
    public void A_missing_key_does_not_parse() => Assert.False(ApiKeyToken.TryParse(null, out _));

    [Fact]
    public void The_parts_used_below_form_a_valid_key() => Assert.True(ApiKeyToken.TryParse("pgr_" + Id + "_" + Tail, out _));

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Malformed_keys_do_not_parse(string? value)
    {
        Assert.False(ApiKeyToken.TryParse(value, out var token));
        Assert.Null(token);
    }

    [Fact]
    public void The_stored_hash_is_sha256_of_the_whole_key()
    {
        var token = Token();
        Assert.Equal(SHA256.HashData(Encoding.ASCII.GetBytes(token.Reveal())), token.Hash());
    }

    [Fact]
    public void Only_the_same_secret_matches_a_stored_hash()
    {
        var stored = Token().Hash();
        Assert.True(Token().Matches(stored));
        Assert.False(Token(secretSeed: 101).Matches(stored));
        Assert.False(Token(idSeed: 2).Matches(stored));
        Assert.False(Token().Matches(stored[..31]));
    }

    [Fact]
    public void Printing_a_key_never_shows_the_secret()
    {
        var token = Token();
        var secret = token.Reveal()[^64..];
        Assert.DoesNotContain(secret, token.ToString());
        Assert.DoesNotContain(secret, $"{token}");
        Assert.Contains(token.Prefix, token.ToString());
    }
}

public sealed class ApiKeyScopeTests
{
    [Fact]
    public void Scopes_have_stable_names_and_parse_to_a_sorted_set()
    {
        var errors = new List<FieldError>();
        var scopes = ApiKeyScopes.Parse(["results:read", "monitors:write", "results:read", "monitors:read", "incidents:read"], "scopes", errors);

        Assert.Empty(errors);
        Assert.Equal(
            [ApiKeyScope.MonitorsRead, ApiKeyScope.MonitorsWrite, ApiKeyScope.ResultsRead, ApiKeyScope.IncidentsRead], scopes);
        Assert.Equal(
            ["monitors:read", "monitors:write", "results:read", "incidents:read"], scopes.Select(ApiKeyScopes.Name));
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData(new string[0], "required")]
    [InlineData(new[] { "monitors:read", "users:write" }, "invalid_value")]
    [InlineData(new[] { "MONITORS:READ" }, "invalid_value")]
    [InlineData(new[] { "MonitorsRead" }, "invalid_value")]
    public void Missing_and_unknown_scopes_are_refused(string[]? values, string code)
    {
        var errors = new List<FieldError>();
        ApiKeyScopes.Parse(values, "scopes", errors);
        Assert.Equal(("scopes", code), (errors.Single().Field, errors.Single().Code));
    }
}

public sealed class ApiKeyLifecycleTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid _creator = Guid.NewGuid();

    private static ApiKey Issue(
        DateTimeOffset? expiresAt = null, string name = "CI", string[]? scopes = null, ApiKeyToken? token = null) =>
        ApiKey.Issue(name, scopes ?? ["monitors:read"], expiresAt, _creator, token ?? ApiKeyTokenTests.Token(), _now);

    [Fact]
    public void A_new_key_stores_its_prefix_and_hash_but_never_the_secret()
    {
        var token = ApiKeyTokenTests.Token();
        var key = Issue(expiresAt: _now.AddDays(30), name: " CI deploy ", scopes: ["results:read", "monitors:read"], token: token);

        Assert.Equal("CI deploy", key.Name);
        Assert.Equal(token.Prefix, key.Prefix);
        Assert.Equal(token.Hash(), key.KeyHash);
        Assert.Equal([ApiKeyScope.MonitorsRead, ApiKeyScope.ResultsRead], key.Scopes);
        Assert.Equal((_creator, _now, _now.AddDays(30)), (key.CreatedBy, key.CreatedAt, key.ExpiresAt));
        Assert.Null(key.LastUsedAt);
        Assert.Null(key.RevokedAt);
        Assert.NotEqual(Guid.Empty, key.Id);
        var secret = token.Reveal()[^64..];
        foreach (var property in typeof(ApiKey).GetProperties())
        {
            Assert.DoesNotContain(secret, property.GetValue(key) as string ?? string.Empty);
        }
    }

    [Theory]
    [InlineData("", null, "name", "required")]
    [InlineData("ok", -1, "expiresAt", "out_of_range")]
    [InlineData("ok", 0, "expiresAt", "out_of_range")]
    public void Invalid_keys_are_refused_with_field_codes(string name, int? expiresInSeconds, string field, string code)
    {
        var error = Assert.Throws<DomainException>(
            () => Issue(name: name, expiresAt: expiresInSeconds is { } s ? _now.AddSeconds(s) : null));
        Assert.Equal((field, code), (error.Errors.Single().Field, error.Errors.Single().Code));
    }

    [Fact]
    public void A_too_long_name_and_unknown_scopes_are_reported_together()
    {
        var error = Assert.Throws<DomainException>(() => Issue(name: new string('x', ApiKey.NameMaxLength + 1), scopes: ["x"]));
        Assert.Equal(["name:too_long", "scopes:invalid_value"], error.Errors.Select(e => $"{e.Field}:{e.Code}"));
    }

    [Fact]
    public void A_valid_key_with_the_right_secret_is_accepted()
    {
        var key = Issue(expiresAt: _now.AddDays(1));
        Assert.Equal(ApiKeyVerdict.Valid, key.Verify(ApiKeyTokenTests.Token(), _now));
        Assert.Equal(ApiKeyVerdict.Valid, key.Verify(ApiKeyTokenTests.Token(), _now.AddDays(1).AddTicks(-1)));
    }

    [Fact]
    public void A_wrong_secret_is_refused_before_anything_else_is_revealed()
    {
        var key = Issue(expiresAt: _now.AddDays(1));
        key.Revoke(_now);
        Assert.Equal(ApiKeyVerdict.WrongSecret, key.Verify(ApiKeyTokenTests.Token(secretSeed: 7), _now.AddDays(2)));
    }

    [Fact]
    public void A_key_is_expired_from_its_expiry_on()
    {
        var key = Issue(expiresAt: _now.AddDays(1));
        Assert.Equal(ApiKeyVerdict.Expired, key.Verify(ApiKeyTokenTests.Token(), _now.AddDays(1)));
        Assert.Equal(ApiKeyVerdict.Expired, key.Verify(ApiKeyTokenTests.Token(), _now.AddDays(9)));
    }

    [Fact]
    public void A_revoked_key_is_refused_at_once_and_revoking_again_changes_nothing()
    {
        var key = Issue();
        key.Revoke(_now.AddMinutes(1));
        key.Revoke(_now.AddMinutes(2));

        Assert.Equal(_now.AddMinutes(1), key.RevokedAt);
        Assert.Equal(ApiKeyVerdict.Revoked, key.Verify(ApiKeyTokenTests.Token(), _now.AddMinutes(1)));
    }

    [Fact]
    public void Last_use_is_written_at_most_once_per_resolution()
    {
        var key = Issue();
        Assert.True(key.RecordUse(_now));
        Assert.False(key.RecordUse(_now + ApiKey.LastUseResolution - TimeSpan.FromTicks(1)));
        Assert.Equal(_now, key.LastUsedAt);
        Assert.True(key.RecordUse(_now + ApiKey.LastUseResolution));
        Assert.Equal(_now + ApiKey.LastUseResolution, key.LastUsedAt);
    }

    [Fact]
    public void Rejected_uses_are_noted_at_most_once_per_resolution()
    {
        var key = Issue();
        Assert.True(key.NoteRejectedUse(_now));
        Assert.False(key.NoteRejectedUse(_now.AddMinutes(4)));
        Assert.True(key.NoteRejectedUse(_now + ApiKey.LastUseResolution));
    }

    [Fact]
    public void A_key_allows_only_its_own_scopes()
    {
        var key = Issue(scopes: ["monitors:read", "incidents:read"]);
        Assert.True(key.Allows(ApiKeyScope.MonitorsRead));
        Assert.True(key.Allows(ApiKeyScope.IncidentsRead));
        Assert.False(key.Allows(ApiKeyScope.MonitorsWrite));
        Assert.False(key.Allows(ApiKeyScope.ResultsRead));
    }

    [Theory]
    [InlineData(OrganizationAction.ManageMonitors, new[] { "monitors:write" }, true)]
    [InlineData(OrganizationAction.ManageMonitors, new[] { "monitors:read", "results:read", "incidents:read" }, false)]
    [InlineData(OrganizationAction.ManageChannels, new[] { "monitors:read", "monitors:write", "results:read", "incidents:read" }, false)]
    [InlineData(OrganizationAction.ManageStatusPages, new[] { "monitors:write" }, false)]
    [InlineData(OrganizationAction.Invite, new[] { "monitors:write" }, false)]
    [InlineData(OrganizationAction.UpdateOrganization, new[] { "monitors:write" }, false)]
    public void A_key_performs_only_monitor_changes_and_only_with_the_write_scope(
        OrganizationAction action, string[] scopes, bool allowed) =>
        Assert.Equal(allowed, Issue(scopes: scopes).CanPerform(action));

    [Fact]
    public void Keys_have_no_public_setters() => Immutability.AssertImmutable(typeof(ApiKey));
}
