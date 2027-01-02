using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;

namespace EyePop;

internal sealed class PipelineApi(Uri pipelineUrl, HttpClient httpClient, TokenStore tokenStore)
{
    private readonly Uri photoUrl = new(pipelineUrl, "/api/v1/pipeline");

    public async Task<PhotoAnswer> PostPhotoAsync(string request, byte[] image, CancellationToken cancellationToken)
    {
        var response = await tokenStore.SendAsync(
            token => PostFormAsync(token, request, image, cancellationToken), cancellationToken).ConfigureAwait(false);
        var answer = await Answer.ReadToEndAsync(response, cancellationToken).ConfigureAwait(false);
        return answer.Read<PhotoAnswer>();
    }

    private async Task<HttpResponseMessage> PostFormAsync(
        string token, string request, byte[] image, CancellationToken cancellationToken)
    {
        var requestPart = new StringContent(request, Encoding.UTF8, MediaTypeNames.Application.Json);
        var imagePart = new ByteArrayContent(image);
        imagePart.Headers.ContentType = new MediaTypeHeaderValue("image/*");
        using var form = new MultipartFormDataContent
        {
            { requestPart, "request" },
            { imagePart, "image", "image" },
        };
        return await httpClient.PostAsync(photoUrl, token, form, cancellationToken).ConfigureAwait(false);
    }
}
