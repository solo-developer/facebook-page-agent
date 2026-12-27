using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

public sealed class PostGenerator(
    HttpClient httpClient,
    IOptions<AgentOptions> options,
    IConfiguration configuration,
    ILogger<PostGenerator> logger)
{
    private const long MaxImageBytes = 15 * 1024 * 1024;
    private const int MaxAvoidedPostLength = 300;

    private readonly AgentOptions _options = options.Value;

    /// <param name="mediaPath">Image or video that will be attached, or null for a text-only post.</param>
    /// <param name="postsToAvoid">Earlier posts whose topics must not be repeated.</param>
    public async Task<string> GenerateAsync(
        string? mediaPath,
        IReadOnlyCollection<string> postsToAvoid,
        CancellationToken cancellationToken)
    {
        var apiKey = configuration["OpenAI:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "OpenAI API key is missing. Set the OpenAI__ApiKey environment variable.");
        }

        if (!Uri.TryCreate(_options.OpenAiEndpoint, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                "Agent:OpenAiEndpoint must be an absolute HTTPS URL.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(new
        {
            model = _options.OpenAiModel,
            temperature = 0.7,
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = "Write one useful Facebook Page post about technical and practical topics. " +
                              "Be accurate, approachable, and specific. Avoid invented facts, clickbait, " +
                              "and claims that you performed actions. Return only the post text, with at " +
                              "most a few relevant hashtags."
                },
                new
                {
                    role = "user",
                    content = await BuildUserContentAsync(mediaPath, postsToAvoid, cancellationToken)
                }
            }
        });

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"AI post generation failed with HTTP {(int)response.StatusCode} ({response.StatusCode}).");
        }

        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        var content = document.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString()
            ?.Trim();

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("The AI provider returned an empty post.");
        }

        return content;
    }

    private async Task<object> BuildUserContentAsync(
        string? mediaPath,
        IReadOnlyCollection<string> postsToAvoid,
        CancellationToken cancellationToken)
    {
        var prompt = new StringBuilder(
            $"Create a fresh post based on this page guidance: {_options.TopicGuidance}");

        if (postsToAvoid.Count > 0)
        {
            prompt.Append(
                "\n\nThe posts below were already written. Choose a clearly different topic, and do not " +
                "reuse their tips, examples, or opening lines:");
            foreach (var post in postsToAvoid)
            {
                var summary = post.ReplaceLineEndings(" ");
                prompt.Append("\n- ").Append(
                    summary.Length > MaxAvoidedPostLength ? summary[..MaxAvoidedPostLength] : summary);
            }
        }

        if (mediaPath is null)
        {
            return prompt.ToString();
        }

        var kind = MediaLibrary.IsVideo(mediaPath) ? "video" : "image";
        var description = await MediaLibrary.ReadDescriptionAsync(mediaPath, cancellationToken);
        var imageUrl = await TryReadImageAsync(mediaPath, cancellationToken);

        prompt.Append(
            $"\n\nThis {kind} will be published with the post, so the post must be about what it shows. " +
            $"File name: {Path.GetFileName(mediaPath)}.");
        if (description is not null)
        {
            prompt.Append($" Description: {description}");
        }

        if (imageUrl is null)
        {
            if (description is null)
            {
                logger.LogWarning(
                    "The AI only knows the file name of {Media}. Add {Media}.txt with a short " +
                    "description so the post matches it.",
                    Path.GetFileName(mediaPath),
                    Path.GetFileName(mediaPath));
            }

            prompt.Append(
                $" You cannot see the {kind}, so do not state details about it that are not given here.");
            return prompt.ToString();
        }

        return new object[]
        {
            new { type = "text", text = prompt.ToString() },
            new { type = "image_url", image_url = new { url = imageUrl, detail = "low" } }
        };
    }

    private async Task<string?> TryReadImageAsync(string mediaPath, CancellationToken cancellationToken)
    {
        if (!_options.SendImagesToAi || MediaLibrary.IsVideo(mediaPath))
        {
            return null;
        }

        if (new FileInfo(mediaPath).Length > MaxImageBytes)
        {
            logger.LogWarning(
                "{Media} is too large to send to the AI provider.",
                Path.GetFileName(mediaPath));
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(mediaPath, cancellationToken);
        return $"data:{MediaLibrary.GetContentType(mediaPath)};base64,{Convert.ToBase64String(bytes)}";
    }
}
