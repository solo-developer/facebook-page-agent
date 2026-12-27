using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>
/// Reads the AI instructions from the text files in the prompts folder. Files are read on every
/// use, so an edit applies to the next draft without a restart.
/// </summary>
public sealed class PromptLibrary(IOptionsMonitor<AgentOptions> options)
{
    public const string Topics = "topics.txt";
    public const string WritePost = "write-post.txt";
    public const string MatchMedia = "match-media.txt";
    public const string CreateImage = "create-image.txt";
    public const string CheckRepeats = "check-repeats.txt";

    public async Task<string> ReadAsync(string fileName, CancellationToken cancellationToken)
    {
        var path = Path.Combine(
            AgentOptions.ResolveDirectory(options.CurrentValue.PromptsDirectory),
            fileName);
        var prompt = File.Exists(path)
            ? (await File.ReadAllTextAsync(path, cancellationToken)).Trim()
            : "";

        return prompt.Length > 0
            ? prompt
            : throw new InvalidOperationException($"The instruction file '{path}' is missing or empty.");
    }
}
