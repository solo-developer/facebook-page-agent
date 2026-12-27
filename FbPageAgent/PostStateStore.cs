using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

public enum DraftStatus
{
    Drafting,
    Illustrating,
    PendingReview,
    Approved,
    Publishing,
    Published,
    Skipped,
    Failed
}

public sealed class PostDraft
{
    public DateOnly Date { get; set; }
    public DraftStatus Status { get; set; }
    public string? Text { get; set; }

    /// <summary>One sentence on what the post covers. Null after a manual edit.</summary>
    public string? Topic { get; set; }

    public string? MediaPath { get; set; }

    /// <summary>True when MediaPath is an AI image made for this text, not a file from the media folder.</summary>
    public bool MediaIsGenerated { get; set; }

    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptUtc { get; set; }
    public string? LastError { get; set; }

    /// <summary>True when the outcome is unknown and the post may already be on the Page.</summary>
    public bool MayBePublished { get; set; }

    /// <summary>Drafts the reviewer turned down today, so the replacement covers something else.</summary>
    public List<string> RejectedTexts { get; set; } = [];
}

/// <param name="Comments">Null when the Page token is not allowed to read comments.</param>
public sealed record Engagement(int Reactions, int? Comments, int Shares)
{
    /// <summary>Comments and shares take more effort than a reaction, so they count double.</summary>
    [JsonIgnore]
    public int Score => Reactions + 2 * ((Comments ?? 0) + Shares);
}

/// <param name="PostId">Facebook's ID. Null for posts from older versions or with an unknown outcome.</param>
public sealed record PublishedPost(
    DateOnly Date,
    string Text,
    string? Topic = null,
    string? MediaFile = null,
    string? PostId = null,
    Engagement? Engagement = null);

public sealed class AgentState
{
    private const int MinDaysOnline = 2;
    private const int MinMeasuredPosts = 10;
    private const int MaxMeasuredPosts = 90;
    private const int MaxPopularTopics = 5;

    public PostDraft? Current { get; set; }
    public string? LastMediaFile { get; set; }

    /// <summary>Every post the agent has published, oldest first.</summary>
    public List<PublishedPost> History { get; set; } = [];

    /// <summary>Why the latest reading of reactions and comments was incomplete, or null.</summary>
    public string? EngagementProblem { get; set; }

    /// <summary>What the latest posts covered, falling back to the text when there is no topic.</summary>
    public IEnumerable<string> RecentTopics(int count) =>
        History.TakeLast(count).Select(post => post.Topic ?? post.Text);

    /// <summary>
    /// The posts that did better than average, best first. Empty until there are enough posts to
    /// compare. New posts are left out because they are still collecting reactions.
    /// </summary>
    public IReadOnlyList<string> PopularTopics(DateOnly today)
    {
        var measured = History
            .Where(post => post.Engagement is not null && post.Date <= today.AddDays(-MinDaysOnline))
            .TakeLast(MaxMeasuredPosts)
            .ToList();
        if (measured.Count < MinMeasuredPosts)
        {
            return [];
        }

        var average = measured.Average(post => post.Engagement!.Score);
        return
        [
            .. measured
                .Where(post => post.Engagement!.Score > average)
                .OrderByDescending(post => post.Engagement!.Score)
                .Take(MaxPopularTopics)
                .Select(post => post.Topic ?? post.Text)
        ];
    }
}

/// <summary>
/// Stores the agent state in one JSON file. A lock file guards every access because the service
/// and the --review command run as separate processes.
/// </summary>
public sealed class PostStateStore(IOptions<AgentOptions> options)
{
    private const int MaxBackups = 30;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _directory = AgentOptions.ResolveDirectory(options.Value.DataDirectory);

    private string StatePath => Path.Combine(_directory, "agent-state.json");

    public async Task<AgentState> ReadAsync(CancellationToken cancellationToken)
    {
        await using var stateLock = await AcquireLockAsync(cancellationToken);
        return await LoadAsync(cancellationToken);
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the latest state and saves it. Nothing is saved when
    /// the callback returns false, which is how callers back out if the state has moved on.
    /// </summary>
    public async Task<bool> UpdateAsync(
        Func<AgentState, bool> change,
        CancellationToken cancellationToken)
    {
        await using var stateLock = await AcquireLockAsync(cancellationToken);
        var state = await LoadAsync(cancellationToken);
        if (!change(state))
        {
            return false;
        }

        var temporaryPath = StatePath + ".tmp";
        await using (var output = File.Create(temporaryPath))
        {
            await JsonSerializer.SerializeAsync(output, state, JsonOptions, cancellationToken);

            // Written to disk before it replaces the old file, so a power failure cannot leave it empty.
            output.Flush(flushToDisk: true);
        }

        File.Move(temporaryPath, StatePath, overwrite: true);
        return true;
    }

    /// <summary>Copies the state to the backups folder, with one file per day, and deletes the oldest copies.</summary>
    public async Task BackUpAsync(DateOnly date, CancellationToken cancellationToken)
    {
        await using var stateLock = await AcquireLockAsync(cancellationToken);
        var directory = Path.Combine(_directory, "backups");
        Directory.CreateDirectory(directory);
        File.Copy(StatePath, Path.Combine(directory, $"agent-state-{date:yyyyMMdd}.json"), overwrite: true);

        foreach (var oldBackup in Directory.GetFiles(directory, "agent-state-????????.json")
                     .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                     .Skip(MaxBackups))
        {
            File.Delete(oldBackup);
        }
    }

    private async Task<AgentState> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(StatePath))
        {
            return new AgentState();
        }

        await using var input = File.OpenRead(StatePath);
        try
        {
            return await JsonSerializer.DeserializeAsync<AgentState>(input, JsonOptions, cancellationToken)
                   ?? new AgentState();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"{StatePath} is damaged. Replace it with the newest file from the backups folder beside it.",
                exception);
        }
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        var lockPath = Path.Combine(_directory, "agent-state.lock");
        var deadline = DateTime.UtcNow + LockTimeout;
        while (true)
        {
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, cancellationToken);
            }
        }
    }
}
