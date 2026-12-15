using System.Security.Cryptography;
using System.Text;

namespace MarvinMcp.Auth;

public static class Pkce
{
    public static bool IsValidVerifier(string? verifier) =>
        verifier is { Length: >= 43 and <= 128 }
        && verifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');

    public static string Challenge(string verifier) =>
        OpaqueTokens.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static bool Verify(string? verifier, string challenge)
    {
        if (!IsValidVerifier(verifier))
        {
            return false;
        }
        var computed = Encoding.ASCII.GetBytes(Challenge(verifier!));
        var expected = Encoding.ASCII.GetBytes(challenge);
        return computed.Length == expected.Length && CryptographicOperations.FixedTimeEquals(computed, expected);
    }
}
