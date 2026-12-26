using System.Net;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;

namespace EyePop;

internal sealed class PipelineApi(Uri pipelineUrl, HttpClient httpClient, TokenStore tokenStore)
{
    private readonly Uri photoUrl = new(pipelineUrl, "/api/v1/pipeline");

    public async Task<PhotoAnswer> PostPhotoAsync(string request, byte[] image, CancellationToken cancellationToken)
    {
        var token = await tokenStore.TokenAsync(cancellationToken).ConfigureAwait(false);
        var answer = await PostFormAsync(token, request, image, cancellationToken).ConfigureAwait(false);
        if (answer.Status == HttpStatusCode.Unauthorized)
        {
            tokenStore.Refuse(token);
            var renewedToken = await tokenStore.TokenAsync(cancellationToken).ConfigureAwait(false);
            answer = await PostFormAsync(renewedToken, request, image, cancellationToken).ConfigureAwait(false);
            if (answer.Status == HttpStatusCode.Unauthorized)
                tokenStore.Refuse(renewedToken);
        }
        return answer.Read<PhotoAnswer>();
    }

    private async Task<Answer> PostFormAsync(string token, string request, byte[] image, CancellationToken cancellationToken)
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
