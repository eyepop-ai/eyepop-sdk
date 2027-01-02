using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace EyePop.Tests;

internal sealed record SentRequest(Uri Url, string? Bearer, string[] Parts, string Body);

internal sealed class FakeEyePop : HttpMessageHandler
{
    private readonly Lock gate = new();
    private readonly List<SentRequest> exchanges = [];
    private readonly List<SentRequest> photos = [];
    private readonly List<SentRequest> reads = [];

    public IReadOnlyList<SentRequest> Exchanges => Snapshot(exchanges);

    public IReadOnlyList<SentRequest> Photos => Snapshot(photos);

    public IReadOnlyList<SentRequest> Reads => Snapshot(reads);

    public FakeTimeProvider Time { get; } = new();

    public Func<CancellationToken, Task<HttpResponseMessage>>? AnswerExchange { get; set; }

    public Func<SentRequest, CancellationToken, Task<HttpResponseMessage>> AnswerPhoto { get; set; } =
        (_, _) => Task.FromResult(Predictions());

    public Func<HttpResponseMessage> AnswerRead { get; set; } = () => Json("{}");

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Predictions() => Json("""{"predictions":[],"milliComputeUnits":1500}""");

    public static HttpResponseMessage Token(string token) => Json($$"""{"access_token":"{{token}}","expires_in":3600}""");

    public Dependencies Dependencies() => EyePop.Dependencies.Real(new HttpClient(this)) with
    {
        TimeProvider = Time,
        Random = new Random(1),
        ReadEnvironment = name => name == "EYEPOP_API_KEY" ? "api-key" : null,
    };

    public EyePopClient Client(EyePopOptions? options = null) => new(options, Dependencies());

    public async Task<T> PassTimeUntilDoneAsync<T>(Task<T> run)
    {
        while (!run.IsCompleted)
        {
            Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }
        return await run;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var parts = request.Content is MultipartFormDataContent form
            ? form.Select(part => $"{part.Headers.ContentDisposition!.Name!.Trim('"')} {part.Headers.ContentType!.MediaType}").ToArray()
            : [];
        var sent = new SentRequest(request.RequestUri!, request.Headers.Authorization?.Parameter, parts, body);
        if (request.RequestUri!.AbsolutePath == "/v1/auth/authenticate")
        {
            var token = $"token-{Record(exchanges, sent)}";
            return await (AnswerExchange?.Invoke(cancellationToken) ?? Task.FromResult(Token(token)));
        }
        if (request.RequestUri!.AbsolutePath.StartsWith("/api/v1/media/", StringComparison.Ordinal))
        {
            Record(reads, sent);
            return AnswerRead();
        }
        Record(photos, sent);
        return await AnswerPhoto(sent, cancellationToken);
    }

    private int Record(List<SentRequest> requests, SentRequest sent)
    {
        lock (gate)
        {
            requests.Add(sent);
            return requests.Count;
        }
    }

    private SentRequest[] Snapshot(List<SentRequest> requests)
    {
        lock (gate)
            return [.. requests];
    }
}
