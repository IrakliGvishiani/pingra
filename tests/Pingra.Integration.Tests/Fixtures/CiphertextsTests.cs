using Pingra.Integration.Tests.Contracts;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>The helper that keeps "the secret is not stored" checks away from random bytes.</summary>
public sealed class CiphertextsTests
{
    [Fact]
    public void A_short_string_inside_a_protected_value_is_not_taken_for_plain_text()
    {
        // The flaky case: base64 of random bytes that happens to contain "T0".
        const string Cipher = "v1:k1:q8T0xZ+/aB9=";
        var (rest, found) = Ciphertexts.TakeOut($"(1,\"https://hooks.example.com/…\",{Cipher},t)");

        Assert.Equal($"(1,\"https://hooks.example.com/…\",{Ciphertexts.Placeholder},t)", rest);
        Assert.Equal([Cipher], found);
        Assert.DoesNotContain("T0", rest, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_text_next_to_protected_values_stays_visible()
    {
        var (rest, found) = Ciphertexts.TakeOut("[{\"name\":\"A\",\"value\":\"v1:key_2-x:AAAA\"},{\"value\":\"token=secret\"},\"v1:k:BBBB==\"]");

        Assert.Contains("token=secret", rest, StringComparison.Ordinal);
        Assert.Equal(["v1:key_2-x:AAAA", "v1:k:BBBB=="], found);
    }

    [Fact]
    public void A_real_protected_value_is_found_whole()
    {
        var protector = AesGcm.Create("k1", ("k1", AesGcm.RandomKey()));
        var cipher = protector.Protect("topsecret").Ciphertext;

        var (rest, found) = Ciphertexts.TakeOut($"[\"{cipher}\"]");

        Assert.Equal([cipher], found);
        Assert.Equal($"[\"{Ciphertexts.Placeholder}\"]", rest);
    }
}
