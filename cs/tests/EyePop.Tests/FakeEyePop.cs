using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace EyePop.Tests;

internal sealed record SentRequest(Uri Url, string? Bearer, string[] Parts, string Body);

internal sealed class FakeEyePop : HttpMessageHandler
{
    private int exchanges;

    public List<SentRequest> Exchanges { get; } = [];

    public List<SentRequest> Photos { get; } = [];

    public FakeTimeProvider Time { get; } = new();

    public Func<CancellationToken, Task<HttpResponseMessage>>? AnswerExchange { get; set; }

    public Func<SentRequest, CancellationToken, Task<HttpResponseMessage>> AnswerPhoto { get; set; } =
        (_, _) => Task.FromResult(Predictions());

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Predictions() => Json("""{"predictions":[],"milliComputeUnits":1500}""");

    public static HttpResponseMessage Token(string token) => Json($$"""{"access_token":"{{token}}","expires_in":3600}""");

    public EyePopClient Client(EyePopOptions? options = null)
    {
        var dependencies = Dependencies.Real(new HttpClient(this)) with
        {
            TimeProvider = Time,
            Random = new Random(1),
            ReadEnvironment = name => name == "EYEPOP_API_KEY" ? "api-key" : null,
        };
        return new EyePopClient(options, dependencies);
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
            Exchanges.Add(sent);
            var token = $"token-{++exchanges}";
            return await (AnswerExchange?.Invoke(cancellationToken) ?? Task.FromResult(Token(token)));
        }
        Photos.Add(sent);
        return await AnswerPhoto(sent, cancellationToken);
    }
}
