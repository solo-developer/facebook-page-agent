using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>Sends requests to the AI providers.</summary>
public sealed class AiClient(
    HttpClient httpClient,
    IOptionsMonitor<AgentOptions> options,
    IConfiguration configuration,
    ILogger<AiClient> logger)
{
    private AgentOptions Settings => options.CurrentValue;

    /// <summary>Asks the text model, using the OpenAI-compatible chat completions format.</summary>
    public async Task<string> CompleteAsync(
        string systemPrompt,
        object userContent,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Settings.FallbackTextModel))
        {
            return await CompleteAsync(Settings.TextModel, systemPrompt, userContent, cancellationToken);
        }

        // An overloaded model can keep a request open for minutes, so do not wait for the full timeout.
        using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeLimit.CancelAfter(TimeSpan.FromSeconds(Settings.TextTimeoutSeconds));
        try
        {
            return await CompleteAsync(Settings.TextModel, systemPrompt, userContent, timeLimit.Token);
        }
        catch (Exception exception) when (
            !cancellationToken.IsCancellationRequested &&
            IsTemporary(exception))
        {
            logger.LogWarning(
                "{Model} is unavailable, so {Fallback} is used instead. {Reason}",
                Settings.TextModel,
                Settings.FallbackTextModel,
                exception.Message);
            return await CompleteAsync(
                Settings.FallbackTextModel,
                systemPrompt,
                userContent,
                cancellationToken);
        }
    }

    /// <summary>Overloaded, out of quota, or not answering: another model may still work.</summary>
    private static bool IsTemporary(Exception exception) =>
        exception is OperationCanceledException ||
        exception is HttpRequestException { StatusCode: { } status } &&
        (status == HttpStatusCode.TooManyRequests || (int)status >= 500);

    private async Task<string> CompleteAsync(
        string model,
        string systemPrompt,
        object userContent,
        CancellationToken cancellationToken)
    {
        // No temperature: some reasoning models reject requests that set it.
        using var document = await PostAsync(
            Settings.TextEndpoint,
            "Ai:TextApiKey",
            new
            {
                model,
                messages = new object[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userContent }
                }
            },
            cancellationToken);
        var content = document.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString()
            ?.Trim();

        return string.IsNullOrEmpty(content)
            ? throw new InvalidOperationException("The AI provider returned an empty answer.")
            : content;
    }

    /// <param name="keyName">Name of the configuration value that holds the API key.</param>
    public async Task<JsonDocument> PostAsync(
        string url,
        string keyName,
        object payload,
        CancellationToken cancellationToken)
    {
        var apiKey = configuration[keyName];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                $"The API key {keyName} is missing. Set the {keyName.Replace(":", "__")} environment " +
                "variable, or use User Secrets during development.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"The AI endpoint must be an absolute HTTPS URL; received '{url}'.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        request.Content = JsonContent.Create(payload);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"The AI request to {endpoint.Host} failed with HTTP {(int)response.StatusCode}: " +
                ReadError(body),
                null,
                response.StatusCode);
        }

        return JsonDocument.Parse(body);
    }

    /// <summary>
    /// Reads {"error":{"message"}} (OpenAI), the same inside an array (Gemini), or
    /// {"errors":[{"message"}]} (Cloudflare).
    /// </summary>
    private static string ReadError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                root = root[0];
            }

            var error = root.TryGetProperty("errors", out var errors) ? errors[0] : root.GetProperty("error");
            return error.GetProperty("message").ToString();
        }
        catch (Exception exception) when (exception is
            JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return "no details given";
        }
    }
}
