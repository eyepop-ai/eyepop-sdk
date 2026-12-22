using System.Text;

namespace EyePop;

/// <summary>
/// Where to connect and how to authenticate. A value left null or blank comes from the environment, read when a Pipeline
/// connects: EYEPOP_URL, EYEPOP_AUTH_URL, EYEPOP_API_KEY and EYEPOP_ACCOUNT_UUID. Connecting checks the values, and fails with
/// <see cref="ErrorKind.InvalidConfig"/> when one is missing or wrong.
/// </summary>
/// <param name="PipelineUrl">The pipeline API root. Neither here nor in the environment: production.</param>
/// <param name="AuthUrl">The authentication service. Neither here nor in the environment: production.</param>
/// <param name="ApiKey">The API key. Printing a Config does not show it.</param>
/// <param name="AccountUuid">The account the token is issued for, as hyphenated or 32-digit hex text.</param>
public sealed record Config(string? PipelineUrl = null, string? AuthUrl = null, string? ApiKey = null, string? AccountUuid = null)
{
    // The default print would write the key into logs.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"PipelineUrl = {PipelineUrl}, AuthUrl = {AuthUrl}, ApiKey = {(ApiKey is null ? null : "***")}, AccountUuid = {AccountUuid}");
        return true;
    }
}
