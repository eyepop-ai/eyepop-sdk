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
/// How long to keep trying: to connect, to reconnect, and to send a source that is not live while the server is overloaded or its
/// queue is full and makes no progress. Null means 15 minutes. Zero or less is refused; <see cref="TimeSpan.MaxValue"/> never gives
/// up. Not read from the environment.
/// <para>For retries it is checked when an attempt fails, so giving up can come later, by one backoff of up to a minute and one attempt.
/// Failures less than 30 healthy seconds apart count as one series, so a drop soon after a long outage can end it without another try.</para>
/// <para>It does not limit how long a Run takes, and an open live source is retried until it is cancelled.</para>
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
