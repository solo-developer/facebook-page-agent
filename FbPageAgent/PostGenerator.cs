using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

public sealed record GeneratedPost(string Text, string Topic);

/// <summary>Every draft the AI wrote was too similar to an earlier post.</summary>
public sealed class DuplicateContentException(string message) : Exception(message);

public sealed class PostGenerator(
    AiClient aiClient,
    IOptionsMonitor<AgentOptions> options,
    PromptLibrary prompts,
    ILogger<PostGenerator> logger)
{
    private const long MaxImageBytes = 15 * 1024 * 1024;
    private const int MaxAvoidedPostLength = 300;
    private const int MaxDrafts = 3;

    private AgentOptions Settings => options.CurrentValue;

    /// <param name="date">Day of the post, which decides the weekday theme.</param>
    /// <param name="mediaPath">Image or video that will be attached, or null for a text-only post.</param>
    /// <param name="postsToAvoid">Topics or texts of earlier posts that must not be repeated.</param>
    /// <param name="popularPosts">Earlier posts that followers responded to most.</param>
    /// <exception cref="DuplicateContentException">No draft was different enough.</exception>
    public async Task<GeneratedPost> GenerateAsync(
        DateOnly date,
        string? mediaPath,
        IReadOnlyCollection<string> postsToAvoid,
        IReadOnlyCollection<string> popularPosts,
        CancellationToken cancellationToken)
    {
        var avoided = postsToAvoid.Select(Shorten).ToList();
        var popular = popularPosts.Select(Shorten).ToList();

        // A post about a photo or video already has its subject.
        var theme = mediaPath is null ? await prompts.ReadThemeAsync(date, cancellationToken) : null;
        for (var attempt = 1; attempt <= MaxDrafts; attempt++)
        {
            // If the theme only leads to repeats, the last draft may be about anything.
            var text = await WriteAsync(
                mediaPath,
                attempt < MaxDrafts ? theme : null,
                avoided,
                popular,
                cancellationToken);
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
            $"Consider adding more topics to {PromptLibrary.Topics} and {PromptLibrary.WeekdayThemes}.");
    }

    private async Task<string> WriteAsync(
        string? mediaPath,
        string? theme,
        IReadOnlyCollection<string> avoided,
        IReadOnlyCollection<string> popular,
        CancellationToken cancellationToken) =>
        PlainText.FromMarkdown(await aiClient.CompleteAsync(
            await prompts.ReadAsync(PromptLibrary.WritePost, cancellationToken),
            await BuildUserContentAsync(mediaPath, theme, avoided, popular, cancellationToken),
            cancellationToken));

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

        // The answer format stays in code because the parsing below depends on it.
        var answer = await aiClient.CompleteAsync(
            await prompts.ReadAsync(PromptLibrary.CheckRepeats, cancellationToken) +
            "\n\nAnswer with JSON only: " +
            "{\"topic\": \"one sentence of at most 20 words naming the draft's specific subject and main " +
            "advice\", \"duplicateOf\": number of the closest repeated post, or 0 if there is none}",
            prompt.ToString(),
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

    private async Task<object> BuildUserContentAsync(
        string? mediaPath,
        string? theme,
        IReadOnlyCollection<string> avoided,
        IReadOnlyCollection<string> popular,
        CancellationToken cancellationToken)
    {
        var prompt = new StringBuilder(
            "Create a fresh post based on this page guidance: " +
            await prompts.ReadAsync(PromptLibrary.Topics, cancellationToken));

        if (theme is not null)
        {
            prompt.Append($"\n\nToday's theme, which the post must fit: {theme}");
        }

        if (mediaPath is null && popular.Count > 0)
        {
            prompt.Append(
                "\n\nFollowers responded best to the earlier posts below. Prefer a new subject that would " +
                "interest the same people, but do not repeat these posts:");
            foreach (var post in popular)
            {
                prompt.Append("\n- ").Append(post);
            }
        }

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

        prompt
            .Append("\n\n")
            .Append(await prompts.ReadAsync(PromptLibrary.MatchMedia, cancellationToken))
            .Append($"\nType: {kind}. File name: {Path.GetFileName(mediaPath)}.");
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
            new { type = "image_url", image_url = new { url = imageUrl } }
        };
    }

    private async Task<string?> TryReadImageAsync(string mediaPath, CancellationToken cancellationToken)
    {
        if (!Settings.SendImagesToAi || MediaLibrary.IsVideo(mediaPath))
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
