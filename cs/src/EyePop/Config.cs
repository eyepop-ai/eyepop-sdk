using System.Text;

namespace EyePop;

/// <summary>
/// Where to connect, how to authenticate and how long to keep trying. A text value left null or blank comes from the environment,
/// read when a Pipeline connects: EYEPOP_URL, EYEPOP_AUTH_URL, EYEPOP_API_KEY and EYEPOP_ACCOUNT_UUID. Connecting checks the values, and fails with
/// <see cref="ErrorKind.InvalidConfig"/> when one is missing or wrong.
/// </summary>
/// <param name="PipelineUrl">The pipeline API root. Neither here nor in the environment: production.</param>
/// <param name="AuthUrl">The authentication service. Neither here nor in the environment: production.</param>
/// <param name="ApiKey">The API key. Printing a Config does not show it.</param>
/// <param name="AccountUuid">The account the token is issued for, as hyphenated or 32-digit hex text.</param>
/// <param name="GiveUpAfter">
/// How long to keep retrying a failing connection, on the first connect and on every reconnect, and how long a source that is not
/// live waits in a full queue without progress. It does not limit how long a Run takes, and an open live source is retried until it
/// is cancelled. Null means 15 minutes. Zero or less is refused. Not read from the environment.
/// </param>
public sealed record Config(
    string? PipelineUrl = null, string? AuthUrl = null, string? ApiKey = null, string? AccountUuid = null, TimeSpan? GiveUpAfter = null)
{
    // The default print would write the key into logs.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"PipelineUrl = {PipelineUrl}, AuthUrl = {AuthUrl}, ApiKey = {(ApiKey is null ? null : "***")}, AccountUuid = {AccountUuid}, GiveUpAfter = {GiveUpAfter}");
        return true;
    }
}
