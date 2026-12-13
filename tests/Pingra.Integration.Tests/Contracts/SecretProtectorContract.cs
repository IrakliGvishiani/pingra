using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pingra.Application.Security;
using Pingra.Domain.Monitors;
using Pingra.Infrastructure;
using Pingra.Infrastructure.Security;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Contracts;

/// <summary>What every ISecretProtector must do, the fake of the unit tests included.</summary>
public abstract class SecretProtectorContract
{
    protected abstract ISecretProtector Protector { get; }

    [Theory]
    [InlineData("x")]
    [InlineData("Bearer abc.def:ghi")]
    [InlineData("grüße 你好 \u0000 \r\n")]
    [InlineData("")]
    public void Unprotect_gives_back_what_was_protected(string text) =>
        Assert.Equal(text, Protector.Unprotect(Protector.Protect(text)));

    [Fact]
    public void Long_values_survive()
    {
        var text = new string('ü', 20_000);
        Assert.Equal(text, Protector.Unprotect(Protector.Protect(text)));
    }

    /// <summary>
    /// A protected value consists of letters, digits and "+/=:_-" only, so a text with a space and "!" cannot turn up in it by
    /// chance, however random the bytes: if it is there, it was stored in plain text.
    /// </summary>
    [Fact]
    public void The_protected_form_does_not_contain_the_text() =>
        Assert.DoesNotContain("top secret!", Protector.Protect("top secret!").Ciphertext, StringComparison.Ordinal);

    [Fact]
    public void The_same_text_is_protected_differently_every_time() =>
        Assert.Equal(200, Enumerable.Range(0, 200).Select(_ => Protector.Protect("same").Ciphertext).Distinct().Count());

    [Theory]
    [InlineData("")]
    [InlineData("topsecret")]
    [InlineData("v1")]
    [InlineData("v1:missing:AAAA")]
    [InlineData("v1:k1:")]
    [InlineData("v1:k1:not base64")]
    [InlineData("v1:k1:AAAA")]
    [InlineData("v1:k1:AAAA:BBBB")]
    [InlineData("v2:k1:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void What_was_not_protected_is_unreadable(string value)
    {
        var ex = Assert.Throws<SecretUnreadableException>(() => Protector.Unprotect(new ProtectedValue(value)));
        Assert.Null(ex.InnerException);
    }
}

public sealed class FakeSecretProtectorContract : SecretProtectorContract
{
    protected override ISecretProtector Protector { get; } = new FakeSecretProtector();
}

public sealed class AesGcmSecretProtectorContract : SecretProtectorContract
{
    protected override ISecretProtector Protector { get; } = AesGcm.Create("k1", ("k1", AesGcm.RandomKey()));
}

public sealed class AesGcmSecretProtectorTests
{
    private const string Text = "topsecret-value";

    [Fact]
    public void The_format_names_version_and_key()
    {
        var parts = AesGcm.Create("k1", ("k1", AesGcm.RandomKey())).Protect(Text).Ciphertext.Split(':');
        Assert.Equal(("v1", "k1"), (parts[0], parts[1]));
        Assert.Equal(12 + Text.Length + 16, Convert.FromBase64String(parts[2]).Length);
    }

    [Fact]
    public void Every_changed_byte_is_detected()
    {
        var protector = AesGcm.Create("k1", ("k1", AesGcm.RandomKey()));
        var blob = Convert.FromBase64String(protector.Protect(Text).Ciphertext.Split(':')[2]);
        for (var i = 0; i < blob.Length; i++)
        {
            var changed = (byte[])blob.Clone();
            changed[i] ^= 1;
            var value = new ProtectedValue($"v1:k1:{Convert.ToBase64String(changed)}");
            Assert.Throws<SecretUnreadableException>(() => protector.Unprotect(value));
        }
    }

    [Fact]
    public void A_truncated_value_is_detected()
    {
        var protector = AesGcm.Create("k1", ("k1", AesGcm.RandomKey()));
        var blob = Convert.FromBase64String(protector.Protect(Text).Ciphertext.Split(':')[2]);
        var value = new ProtectedValue($"v1:k1:{Convert.ToBase64String(blob[..^1])}");
        Assert.Throws<SecretUnreadableException>(() => protector.Unprotect(value));
    }

    [Fact]
    public void The_key_id_is_authenticated_even_if_both_ids_have_the_same_key()
    {
        var key = AesGcm.RandomKey();
        var protector = AesGcm.Create("k1", ("k1", key), ("k2", key));
        var relabelled = protector.Protect(Text).Ciphertext.Replace("v1:k1:", "v1:k2:", StringComparison.Ordinal);
        Assert.Throws<SecretUnreadableException>(() => protector.Unprotect(new ProtectedValue(relabelled)));
    }

    [Fact]
    public void Another_key_cannot_read_it()
    {
        var value = AesGcm.Create("k1", ("k1", AesGcm.RandomKey())).Protect(Text);
        var other = AesGcm.Create("k1", ("k1", AesGcm.RandomKey()));
        Assert.Throws<SecretUnreadableException>(() => other.Unprotect(value));
    }

    [Fact]
    public void After_a_rotation_old_values_are_readable_and_new_ones_use_the_new_key()
    {
        var old = AesGcm.RandomKey();
        var before = AesGcm.Create("k1", ("k1", old)).Protect(Text);

        var rotated = AesGcm.Create("k2", ("k1", old), ("k2", AesGcm.RandomKey()));

        Assert.Equal(Text, rotated.Unprotect(before));
        Assert.StartsWith("v1:k2:", rotated.Protect(Text).Ciphertext, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_old_key_old_values_are_lost()
    {
        var before = AesGcm.Create("k1", ("k1", AesGcm.RandomKey())).Protect(Text);
        var withoutOld = AesGcm.Create("k2", ("k2", AesGcm.RandomKey()));
        Assert.Throws<SecretUnreadableException>(() => withoutOld.Unprotect(before));
    }

    [Fact]
    public void Nonces_differ()
    {
        var protector = AesGcm.Create("k1", ("k1", AesGcm.RandomKey()));
        var nonces = Enumerable.Range(0, 1000)
            .Select(_ => Convert.ToHexString(Convert.FromBase64String(protector.Protect(Text).Ciphertext.Split(':')[2])[..12]));
        Assert.Equal(1000, nonces.Distinct().Count());
    }

    [Fact]
    public void Exceptions_contain_neither_key_nor_text()
    {
        var key = AesGcm.RandomKey();
        var protector = AesGcm.Create("k1", ("k1", key));
        var cipher = protector.Protect(Text).Ciphertext;
        var ex = Assert.Throws<SecretUnreadableException>(() => protector.Unprotect(new ProtectedValue(cipher[..^6] + "AAAAAA")));
        Assert.All(new[] { key, Text, cipher.Split(':')[2][..20] }, s => Assert.DoesNotContain(s, ex.ToString(), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("k1", "k1", "")]
    [InlineData("k1", "k1", "not base64 !")]
    [InlineData("k1", "k1", "c2hvcnQ=")]
    [InlineData("k1", "k1", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("other", "k1", null)]
    [InlineData("", "k1", null)]
    [InlineData("a:b", "a:b", null)]
    public void Invalid_options_are_refused_without_showing_the_key(string active, string id, string? key)
    {
        var value = key ?? AesGcm.RandomKey();
        var ex = Assert.Throws<OptionsValidationException>(() => AesGcm.Create(active, (id, value)));
        if (value.Length > 0)
        {
            Assert.DoesNotContain(value, ex.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Missing_options_are_refused() => Assert.Throws<OptionsValidationException>(() => AesGcm.Create("k1"));
}

internal static class AesGcm
{
    public static string RandomKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(SecretEncryptionOptions.KeyBytes));

    public static ISecretProtector Create(string active, params (string Id, string Key)[] keys)
    {
        // "a:b" cannot be expressed as a configuration key, so the options are set directly.
        var services = new ServiceCollection().AddPingraSecrets(new ConfigurationBuilder().Build());
        services.Configure<SecretEncryptionOptions>(options =>
        {
            options.ActiveKeyId = active;
            options.Keys = keys.ToDictionary(k => k.Id, k => k.Key);
        });
        return services.BuildServiceProvider().GetRequiredService<ISecretProtector>();
    }
}
