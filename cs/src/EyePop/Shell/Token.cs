using System.Text;

namespace EyePop.Shell;

/// <summary>The short-lived credential the exchange returns. Its printed form never holds the JWT.</summary>
internal sealed record Token(string Jwt, DateTimeOffset ExpiresAt)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Jwt = ***, ExpiresAt = {ExpiresAt:O}");
        return true;
    }
}
