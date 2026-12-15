using System.Security.Cryptography;
using System.Text;
using MarvinMcp.Auth;

namespace MarvinMcp.Tests;

public sealed class CryptoPkceTests
{
    private static byte[] Key(byte value) => [.. Enumerable.Repeat(value, 32)];

    [Fact]
    public void Cipher_RoundTrip_UsesRandomNonce()
    {
        var cipher = new TokenCipher(Key(7));
        var first = cipher.Encrypt("secret-token");
        var second = cipher.Encrypt("secret-token");

        Assert.NotEqual(first, second);
        Assert.Equal("secret-token", cipher.Decrypt(first));
        Assert.Equal("secret-token", cipher.Decrypt(second));
        Assert.DoesNotContain("secret-token", Encoding.UTF8.GetString(first));
    }

    [Fact]
    public void Cipher_TamperingAndWrongKeyFail()
    {
        var cipher = new TokenCipher(Key(7));
        var data = cipher.Encrypt("secret-token");
        data[^1] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => cipher.Decrypt(data));

        var other = new TokenCipher(Key(8));
        var valid = cipher.Encrypt("secret-token");
        Assert.ThrowsAny<CryptographicException>(() => other.Decrypt(valid));
    }

    [Fact]
    public void Cipher_Requires32ByteKey()
    {
        Assert.Throws<ArgumentException>(() => new TokenCipher(new byte[16]));
    }

    [Fact]
    public void OpaqueTokens_AreRandomUrlSafeAndHashed()
    {
        var first = OpaqueTokens.New();
        var second = OpaqueTokens.New();
        Assert.NotEqual(first, second);
        Assert.Equal(43, first.Length);
        Assert.DoesNotContain('+', first);
        Assert.DoesNotContain('/', first);
        Assert.DoesNotContain('=', first);

        var hash = OpaqueTokens.Hash(first);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, OpaqueTokens.Hash(first));
        Assert.NotEqual(hash, OpaqueTokens.Hash(second));
    }

    [Fact]
    public void Pkce_MatchesRfc7636Vector()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge(verifier));
        Assert.True(Pkce.Verify(verifier, "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
        Assert.False(Pkce.Verify("a-different-verifier-that-is-long-enough-1234567890", "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too-short")]
    [InlineData("has space in it and is long enough to pass the length check 1234567890")]
    public void Pkce_RejectsBadVerifier(string? verifier)
    {
        Assert.False(Pkce.IsValidVerifier(verifier));
        Assert.False(Pkce.Verify(verifier, "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
    }
}
