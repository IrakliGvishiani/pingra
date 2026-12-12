using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Pingra.Infrastructure.Security;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Security;

[Collection(ApiCollection.Name)]
public sealed class StartupGuardTests(ApiFixture fixture)
{
    private const string DevKey = "pingra_dev_change_me_jwt_signing_key_for_local_use_only";
    private const string DevDatabase = "Host=127.0.0.1;Port=1;Password=pingra_dev_change_me";

    /// <summary>
    /// The whole sentence of the placeholder guard. It names every key that holds a placeholder, so comparing all of it also
    /// shows that no other setting stopped the host and that no other key was taken for one.
    /// </summary>
    private static void AssertRefusesPlaceholders(Exception error, string environment, string key)
    {
        var refusal = Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(
            $"Refusing to start in environment {environment}: development placeholder values are configured for {key}. "
            + "Placeholders are for local development only.",
            refusal.Message);
    }

    /// <summary>An options validation failure of exactly these options, with exactly this message among its failures.</summary>
    private static void AssertInvalidOptions<TOptions>(Exception error, string failure)
    {
        var invalid = Assert.IsType<OptionsValidationException>(error);
        Assert.Equal(typeof(TOptions), invalid.OptionsType);
        Assert.Contains(invalid.Failures, f => f.Contains(failure, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Api_refuses_the_development_signing_key_outside_Development(string environment)
    {
        await using var factory = await fixture.CreateFactoryAsync(environment, jwtSigningKey: DevKey);
        var ex = Assert.ThrowsAny<Exception>(() => factory.Server);
        AssertRefusesPlaceholders(ex, environment, "Jwt:SigningKey");
        Assert.DoesNotContain(DevKey, ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Api_refuses_a_placeholder_connection_string_outside_Development()
    {
        await using var factory = await fixture.CreateFactoryAsync(
            "Production",
            databaseConnectionString: DevDatabase,
            settings: new()
            {
                ["Database:ConnectionString"] = DevDatabase,
                ["Database:MigrationConnectionString"] = "Host=127.0.0.1;Port=1", // not a placeholder: one key at a time
            });
        AssertRefusesPlaceholders(Assert.ThrowsAny<Exception>(() => factory.Server), "Production", "Database:ConnectionString");
    }

    [Theory]
    [InlineData("", "The SigningKey field is required.")]
    [InlineData("only-31-bytes-long-aaaaaaaaaaaa", "Jwt:SigningKey must be at least 32 bytes long.")]
    public async Task Api_refuses_a_short_signing_key(string key, string failure)
    {
        await using var factory = await fixture.CreateFactoryAsync("Production", jwtSigningKey: key);
        AssertInvalidOptions<JwtOptions>(Assert.ThrowsAny<Exception>(() => factory.Server), failure);
    }

    [Fact]
    public async Task Api_starts_in_Production_with_real_values_and_in_Development_with_placeholders()
    {
        await using var production = await fixture.CreateFactoryAsync("Production");
        Assert.NotNull(production.Server);
        await using var development = await fixture.CreateFactoryAsync(jwtSigningKey: DevKey);
        Assert.NotNull(development.Server);
    }

    [Theory]
    [InlineData("pingra_dev_change_me", true)]
    [InlineData("CHANGEME", true)]
    [InlineData("Change-Me-now", true)]
    [InlineData("f3b1c9d27a", false)]
    public void Recognizes_placeholders(string value, bool expected) =>
        Assert.Equal(expected, DevelopmentPlaceholderGuard.IsPlaceholder(value));

    [Theory]
    [InlineData("Database:ConnectionString")]
    [InlineData("Redis:ConnectionString")]
    [InlineData("Jwt:SigningKey")]
    [InlineData("Email:Password")]
    [InlineData("Secrets:Encryption:Keys:any")]
    [InlineData("ConnectionStrings:Any")]
    public void Every_secret_section_is_guarded(string key)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = "x_change_me_x" })
            .Build();
        Assert.Equal([key], DevelopmentPlaceholderGuard.FindPlaceholders(config));
    }

    [Fact]
    public async Task Api_refuses_a_placeholder_encryption_key()
    {
        var placeholder = Convert.ToBase64String("pingra_dev_change_me_32_bytes_ok"u8);
        await using var factory = await fixture.CreateFactoryAsync("Production", settings: new() { ["Secrets:Encryption:Keys:test"] = placeholder });
        var ex = Assert.ThrowsAny<Exception>(() => factory.Server);
        AssertRefusesPlaceholders(ex, "Production", "Secrets:Encryption:Keys:test");
        Assert.DoesNotContain(placeholder, ex.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "Secrets:Encryption:Keys:test must be the base64 form of 32 bytes.")] // present, but empty
    [InlineData("c2hvcnQ=", "Secrets:Encryption:Keys:test must be the base64 form of 32 bytes.")]
    public async Task Api_refuses_a_missing_or_short_encryption_key(string? key, string failure)
    {
        await using var factory = await fixture.CreateFactoryAsync("Production", settings: new() { ["Secrets:Encryption:Keys:test"] = key });
        var ex = Assert.ThrowsAny<Exception>(() => factory.Server);
        AssertInvalidOptions<SecretEncryptionOptions>(ex, failure);
        if (key is not null)
        {
            Assert.DoesNotContain(key, ex.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_development_key_is_recognized_although_it_is_base64()
    {
        Assert.True(DevelopmentPlaceholderGuard.IsPlaceholder(Convert.ToBase64String("pingra_dev_change_me_32_bytes_ok"u8)));
        Assert.False(DevelopmentPlaceholderGuard.IsPlaceholder(Convert.ToBase64String(new byte[32])));
    }
}
