using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>
/// The request reached Facebook, or may have, but its outcome is unknown. Retrying could create
/// a duplicate post.
/// </summary>
public sealed class PublishOutcomeUnknownException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class FacebookPublisher(
    HttpClient httpClient,
    IOptionsMonitor<AgentOptions> options,
    IConfiguration configuration)
{
    private AgentOptions Settings => options.CurrentValue;

    /// <returns>Facebook's ID for the post.</returns>
    /// <exception cref="PublishOutcomeUnknownException">The post may have been published.</exception>
    /// <remarks>Any other exception means the post was not published and a retry is safe.</remarks>
    public async Task<string> PublishAsync(
        string message,
        string? mediaPath,
        CancellationToken cancellationToken)
    {
        var pageId = Settings.FacebookPageId;
        var pageToken = configuration["Facebook:PageAccessToken"];
        if (string.IsNullOrWhiteSpace(pageId) || string.IsNullOrWhiteSpace(pageToken))
        {
            throw new InvalidOperationException(
                "Facebook credentials are missing. Configure Agent:FacebookPageId and " +
                "the Facebook__PageAccessToken environment variable.");
        }

        if (!Uri.TryCreate(
                $"https://graph.facebook.com/{Settings.FacebookGraphApiVersion}/{Uri.EscapeDataString(pageId)}/",
                UriKind.Absolute,
                out var apiRoot))
        {
            throw new InvalidOperationException("Agent:FacebookGraphApiVersion is invalid.");
        }

        var isVideo = mediaPath is not null && MediaLibrary.IsVideo(mediaPath);
        var edge = mediaPath is null ? "feed" : isVideo ? "videos" : "photos";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(apiRoot, edge));

        if (mediaPath is null)
        {
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["message"] = message,
                ["access_token"] = pageToken
            });
        }
        else
        {
            var fileStream = File.OpenRead(mediaPath);
            var multipart = new MultipartFormDataContent();
            multipart.Add(new StringContent(pageToken), "access_token");
            multipart.Add(new StringContent(message), isVideo ? "description" : "caption");

            var source = new StreamContent(fileStream);
            source.Headers.ContentType =
                new MediaTypeHeaderValue(MediaLibrary.GetContentType(mediaPath));
            multipart.Add(source, "source", Path.GetFileName(mediaPath));
            request.Content = multipart;
        }

        int statusCode;
        string body;
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            statusCode = (int)response.StatusCode;
            body = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError is
            HttpRequestError.NameResolutionError or
            HttpRequestError.ConnectionError or
            HttpRequestError.SecureConnectionError or
            HttpRequestError.ProxyTunnelError)
        {
            throw new InvalidOperationException(
                $"Could not connect to Facebook: {exception.Message}",
                exception);
        }
        catch (Exception exception)
        {
            throw new PublishOutcomeUnknownException(
                $"The connection to Facebook failed before it confirmed the post: {exception.Message}",
                exception);
        }

        return ReadPostId(statusCode, body);
    }

    private static string ReadPostId(int statusCode, string body)
    {
        string? postId = null;
        string? graphError = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                // For a photo, "id" is the photo itself and "post_id" is the post that shows it.
                if (root.TryGetProperty("post_id", out var id) || root.TryGetProperty("id", out id))
                {
                    postId = id.ToString();
                }

                if (root.TryGetProperty("error", out var error))
                {
                    graphError = error.ValueKind == JsonValueKind.Object &&
                                 error.TryGetProperty("message", out var errorMessage)
                        ? errorMessage.ToString()
                        : "The Graph API returned an error.";
                }
            }
        }
        catch (JsonException)
        {
            // Not a Graph API answer, for example a gateway error page. Handled below.
        }

        // An explicit Graph error or a 4xx status is a refusal, so nothing was published.
        if (graphError is not null || statusCode is >= 400 and < 500)
        {
            throw new InvalidOperationException(
                $"Facebook refused the post (HTTP {statusCode}): {graphError ?? "no details given"}");
        }

        if (statusCode is < 200 or >= 300 || string.IsNullOrEmpty(postId))
        {
            throw new PublishOutcomeUnknownException(
                $"Facebook answered with HTTP {statusCode} but did not confirm the post.");
        }

        return postId;
    }
}
