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

public sealed record PublishedPost(DateOnly Date, string Text, string? Topic = null, string? MediaFile = null);

public sealed class AgentState
{
    public PostDraft? Current { get; set; }
    public string? LastMediaFile { get; set; }

    /// <summary>Every post the agent has published, oldest first.</summary>
    public List<PublishedPost> History { get; set; } = [];

    /// <summary>What the latest posts covered, falling back to the text when there is no topic.</summary>
    public IEnumerable<string> RecentTopics(int count) =>
        History.TakeLast(count).Select(post => post.Topic ?? post.Text);
}

/// <summary>
/// Stores the agent state in one JSON file. A lock file guards every access because the service
/// and the --review command run as separate processes.
/// </summary>
public sealed class PostStateStore(IOptions<AgentOptions> options)
{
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
        }

        File.Move(temporaryPath, StatePath, overwrite: true);
        return true;
    }

    private async Task<AgentState> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(StatePath))
        {
            return new AgentState();
        }

        await using var input = File.OpenRead(StatePath);
        return await JsonSerializer.DeserializeAsync<AgentState>(input, JsonOptions, cancellationToken)
               ?? new AgentState();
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
