namespace EyePop;

internal sealed class RecordingApi(Settings settings, Dependencies dependencies, TokenStore tokenStore)
{
    public Task<T> GetAsync<T>(
        string pathAndQuery, Func<HttpResponseMessage, CancellationToken, Task<T>> readAsync, CancellationToken cancellationToken)
    {
        var url = new Uri(settings.PipelineUrl, $"/api/v1/media/{pathAndQuery}");
        return Retry.RunAsync(
            tryCancellation => GetOnceAsync(url, readAsync, tryCancellation),
            settings.Timeout,
            dependencies,
            (_, _) => ValueTask.CompletedTask,
            cancellationToken);
    }

    private async Task<T> GetOnceAsync<T>(
        Uri url, Func<HttpResponseMessage, CancellationToken, Task<T>> readAsync, CancellationToken cancellationToken)
    {
        var response = await tokenStore.SendAsync(
            token => dependencies.HttpClient.GetAsync(url, token, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return await readAsync(response, cancellationToken).ConfigureAwait(false);

        var answer = await Answer.ReadToEndAsync(response, cancellationToken).ConfigureAwait(false);
        throw answer.ToRefusal(codeField: "reason");
    }
}
