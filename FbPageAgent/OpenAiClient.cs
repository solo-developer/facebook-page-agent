using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace FbPageAgent;

/// <summary>Sends authenticated JSON requests to an OpenAI-compatible API.</summary>
public sealed class OpenAiClient(HttpClient httpClient, IConfiguration configuration)
{
    public async Task<JsonDocument> PostAsync(
        string url,
        object payload,
        CancellationToken cancellationToken)
    {
        var apiKey = configuration["OpenAI:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "OpenAI API key is missing. Set the OpenAI__ApiKey environment variable.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"The AI endpoint must be an absolute HTTPS URL; received '{url}'.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(payload);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"The AI request failed with HTTP {(int)response.StatusCode}: {ReadError(body)}");
        }

        return JsonDocument.Parse(body);
    }

    private static string ReadError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.GetProperty("error").GetProperty("message").ToString();
        }
        catch (Exception exception) when (exception is
            JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "no details given";
        }
    }
}
