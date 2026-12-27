using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

public sealed record GeneratedPost(string Text, string Topic);

/// <summary>Every draft the AI wrote was too similar to an earlier post.</summary>
public sealed class DuplicateContentException(string message) : Exception(message);

public sealed class PostGenerator(
    HttpClient httpClient,
    IOptions<AgentOptions> options,
    IConfiguration configuration,
    ILogger<PostGenerator> logger)
{
    private const long MaxImageBytes = 15 * 1024 * 1024;
    private const int MaxAvoidedPostLength = 300;
    private const int MaxDrafts = 3;

    private readonly AgentOptions _options = options.Value;

    /// <param name="mediaPath">Image or video that will be attached, or null for a text-only post.</param>
    /// <param name="postsToAvoid">Topics or texts of earlier posts that must not be repeated.</param>
    /// <exception cref="DuplicateContentException">No draft was different enough.</exception>
    public async Task<GeneratedPost> GenerateAsync(
        string? mediaPath,
        IReadOnlyCollection<string> postsToAvoid,
        CancellationToken cancellationToken)
    {
        var avoided = postsToAvoid.Select(Shorten).ToList();
        for (var attempt = 1; attempt <= MaxDrafts; attempt++)
        {
            var text = await WriteAsync(mediaPath, avoided, cancellationToken);
            var (topic, similarTo) = await CheckAsync(text, avoided, cancellationToken);
            if (similarTo is null)
            {
                return new GeneratedPost(text, topic);
            }

            logger.LogInformation(
                "Discarded a draft about \"{Topic}\" because it is too similar to \"{Earlier}\".",
                topic,
                similarTo);
            avoided.Add(Shorten(topic));
        }

        throw new DuplicateContentException(
            $"All {MaxDrafts} drafts were too similar to earlier posts. " +
            "Consider widening Agent:TopicGuidance.");
    }

    private async Task<string> WriteAsync(
        string? mediaPath,
        IReadOnlyCollection<string> avoided,
        CancellationToken cancellationToken) =>
        await CompleteAsync(
            "Write one useful Facebook Page post about technical and practical topics. " +
            "Be accurate, approachable, and specific. Avoid invented facts, clickbait, " +
            "and claims that you performed actions. Return only the post text, with at " +
            "most a few relevant hashtags.",
            await BuildUserContentAsync(mediaPath, avoided, cancellationToken),
            0.7,
            cancellationToken);

    /// <summary>Names the draft's topic and finds the earlier post it repeats, if there is one.</summary>
    private async Task<(string Topic, string? SimilarTo)> CheckAsync(
        string text,
        IReadOnlyList<string> earlierPosts,
        CancellationToken cancellationToken)
    {
        var prompt = new StringBuilder("Earlier posts:");
        for (var index = 0; index < earlierPosts.Count; index++)
        {
            prompt.Append($"\n{index + 1}. {earlierPosts[index]}");
        }

        if (earlierPosts.Count == 0)
        {
            prompt.Append(" none");
        }

        prompt.Append("\n\nNew draft:\n").Append(text);

        var answer = await CompleteAsync(
            "You check a Facebook Page for repeated content. Compare the new draft with the numbered " +
            "earlier posts. It is a repeat if a follower would feel they had already read it: the same " +
            "subject with the same main advice, even in different words. Sharing only a broad field, " +
            "such as cybersecurity, is not a repeat. Answer with JSON only: " +
            "{\"topic\": \"one sentence of at most 20 words naming the draft's specific subject and main " +
            "advice\", \"duplicateOf\": number of the closest repeated post, or 0 if there is none}",
            prompt.ToString(),
            0,
            cancellationToken);

        try
        {
            // Some models wrap JSON in a code block, so read only the object itself.
            var start = answer.IndexOf('{');
            var end = answer.LastIndexOf('}');
            using var document = JsonDocument.Parse(answer[Math.Max(start, 0)..(end + 1)]);
            var topic = document.RootElement.GetProperty("topic").GetString()?.Trim();
            var duplicateOf = document.RootElement.GetProperty("duplicateOf").GetInt32();
            if (!string.IsNullOrEmpty(topic) && duplicateOf >= 0 && duplicateOf <= earlierPosts.Count)
            {
                return (topic, duplicateOf == 0 ? null : earlierPosts[duplicateOf - 1]);
            }
        }
        catch (Exception exception) when (exception is
            JsonException or InvalidOperationException or KeyNotFoundException or
            FormatException or ArgumentOutOfRangeException)
        {
            // Reported below: an unchecked draft must not be used.
        }

        throw new InvalidOperationException(
            "The AI provider did not give a usable answer to the repeated-content check.");
    }

    private static string Shorten(string post)
    {
        var line = post.ReplaceLineEndings(" ");
        return line.Length > MaxAvoidedPostLength ? line[..MaxAvoidedPostLength] : line;
    }

    private async Task<string> CompleteAsync(
        string systemPrompt,
        object userContent,
        double temperature,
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
            temperature,
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = systemPrompt
                },
                new
                {
                    role = "user",
                    content = userContent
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
            throw new InvalidOperationException("The AI provider returned an empty answer.");
        }

        return content;
    }

    private async Task<object> BuildUserContentAsync(
        string? mediaPath,
        IReadOnlyCollection<string> avoided,
        CancellationToken cancellationToken)
    {
        var prompt = new StringBuilder(
            $"Create a fresh post based on this page guidance: {_options.TopicGuidance}");

        if (avoided.Count > 0)
        {
            prompt.Append(
                "\n\nThese topics were already covered. Choose a clearly different topic, and do not " +
                "reuse their tips or examples:");
            foreach (var post in avoided)
            {
                prompt.Append("\n- ").Append(post);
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
