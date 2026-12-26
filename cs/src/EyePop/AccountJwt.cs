using System.Buffers.Text;
using System.Text.Json;

namespace EyePop;

internal static class AccountJwt
{
    private const string AccountClaim = "https://ident.eyepop.ai/account-uuid";

    public static bool NamesAnAccount(string credential)
    {
        var parts = credential.Split('.');
        if (parts.Length < 2)
            return false;

        try
        {
            var payload = Base64Url.DecodeFromChars(parts[1]);
            var claims = JsonElement.Parse(payload);
            return claims.ValueKind == JsonValueKind.Object
                && claims.TryGetProperty(AccountClaim, out var account)
                && account.ValueKind == JsonValueKind.String
                && account.GetString() != "";
        }
        catch (Exception failure) when (failure is FormatException or JsonException)
        {
            return false;
        }
    }
}
