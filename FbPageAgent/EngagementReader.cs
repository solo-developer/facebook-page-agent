using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>
/// Reads how many reactions, comments, and shares the recent posts have, and saves the numbers with
/// the post history. Only totals are requested, never who reacted or what they wrote.
/// </summary>
public sealed class EngagementReader(
    HttpClient httpClient,
    IOptionsMonitor<AgentOptions> options,
    IConfiguration configuration,
    PostStateStore stateStore,
    PostSchedule schedule,
    ILogger<EngagementReader> logger)
{
    /// <summary>Older posts keep the numbers they had, because they rarely change any more.</summary>
    private const int TrackedDays = 30;

    private const int MissingObject = 100;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(2);

    private sealed class GraphException(int code, string message) : Exception(message)
    {
        public int Code => code;
        public bool IsPermissionError => code is 10 or (>= 200 and <= 299);
    }

    /// <summary>Updates the numbers. A failure is saved and logged, and never stops the agent.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeLimit.CancelAfter(TimeLimit);
            var found = new Dictionary<string, Engagement>();
            string? problem;
            try
            {
                problem = await ReadPostsAsync(found, timeLimit.Token);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                problem = exception is OperationCanceledException
                    ? "Facebook took too long to answer."
                    : exception.Message;
            }

            await stateStore.UpdateAsync(state =>
            {
                state.EngagementProblem = problem;
                for (var index = 0; index < state.History.Count; index++)
                {
                    if (state.History[index].PostId is { } postId && found.TryGetValue(postId, out var engagement))
                    {
                        state.History[index] = state.History[index] with { Engagement = engagement };
                    }
                }

                return true;
            }, cancellationToken);

            if (problem is not null)
            {
                logger.LogWarning("Not all reactions and comments could be read: {Reason}", problem);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The reactions and comments could not be saved.");
        }
    }

    /// <returns>What went wrong, or null.</returns>
    private async Task<string?> ReadPostsAsync(
        Dictionary<string, Engagement> found,
        CancellationToken cancellationToken)
    {
        var firstDay = DateOnly.FromDateTime(schedule.LocalNow).AddDays(-TrackedDays);
        var posts = (await stateStore.ReadAsync(cancellationToken)).History
            .Where(post => post.PostId is not null && post.Date >= firstDay)
            .ToList();

        string? commentProblem = null;
        string? missingProblem = null;
        foreach (var post in posts)
        {
            try
            {
                try
                {
                    found[post.PostId!] = await ReadPostAsync(post, commentProblem is null, cancellationToken);
                }
                catch (GraphException exception) when (commentProblem is null && exception.IsPermissionError)
                {
                    // Comments need a permission of their own, so try again without them.
                    found[post.PostId!] = await ReadPostAsync(post, false, cancellationToken);
                    commentProblem = $"Comments are not counted: {exception.Message}";
                }
            }
            catch (GraphException exception) when (exception.Code == MissingObject)
            {
                // Usually a post that was deleted from the Page. It is only a problem if it happens to all.
                missingProblem = exception.Message;
            }
        }

        return commentProblem ?? (found.Count == 0 ? missingProblem : null);
    }

    private async Task<Engagement> ReadPostAsync(
        PublishedPost post,
        bool includeComments,
        CancellationToken cancellationToken)
    {
        var token = configuration["Facebook:PageAccessToken"];
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Facebook:PageAccessToken is missing.");
        }

        // Videos have likes instead of reactions, and no share count.
        var isVideo = post.MediaFile is not null && MediaLibrary.IsVideo(post.MediaFile);
        var reactions = isVideo ? "likes" : "reactions";
        var fields = $"{reactions}.limit(0).summary({(isVideo ? "true" : "total_count")})" +
                     (includeComments ? ",comments.limit(0).summary(true)" : "") +
                     (isVideo ? "" : ",shares");

        // The URL contains the token, so it must never appear in a log or an error message.
        using var response = await httpClient.GetAsync(
            $"https://graph.facebook.com/{options.CurrentValue.FacebookGraphApiVersion}/" +
            $"{Uri.EscapeDataString(post.PostId!)}?fields={Uri.EscapeDataString(fields)}" +
            $"&access_token={Uri.EscapeDataString(token.Trim())}",
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                throw new GraphException(
                    error.TryGetProperty("code", out var code) ? code.GetInt32() : 0,
                    error.TryGetProperty("message", out var message) ? message.ToString() : "no details given");
            }

            if (response.IsSuccessStatusCode)
            {
                return new Engagement(
                    ReadTotal(root, reactions),
                    includeComments ? ReadTotal(root, "comments") : null,
                    root.TryGetProperty("shares", out var shares) ? shares.GetProperty("count").GetInt32() : 0);
            }
        }
        catch (Exception exception) when (exception is
            JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // Not the expected answer. Reported below.
        }

        throw new InvalidOperationException(
            $"Facebook gave an unexpected answer (HTTP {(int)response.StatusCode}).");
    }

    private static int ReadTotal(JsonElement post, string edge) =>
        post.GetProperty(edge).GetProperty("summary").GetProperty("total_count").GetInt32();
}
