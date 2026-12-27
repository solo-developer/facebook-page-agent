using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>
/// Reads the AI instructions from the text files in the prompts folder. Files are read on every
/// use, so an edit applies to the next draft without a restart.
/// </summary>
public sealed class PromptLibrary(IOptionsMonitor<AgentOptions> options, ILogger<PromptLibrary> logger)
{
    public const string Topics = "topics.txt";
    public const string WeekdayThemes = "weekday-themes.txt";
    public const string WritePost = "write-post.txt";
    public const string MatchMedia = "match-media.txt";
    public const string CreateImage = "create-image.txt";
    public const string CheckRepeats = "check-repeats.txt";

    private string GetPath(string fileName) =>
        Path.Combine(AgentOptions.ResolveDirectory(options.CurrentValue.PromptsDirectory), fileName);

    /// <summary>
    /// Finds the day's theme in lines such as "Monday: Programming tips". A weekday with several
    /// lines alternates between them. Null when there is no theme for that day.
    /// </summary>
    public async Task<string?> ReadThemeAsync(DateOnly date, CancellationToken cancellationToken)
    {
        var path = GetPath(WeekdayThemes);
        if (!File.Exists(path))
        {
            return null;
        }

        var themes = new List<string>();
        foreach (var line in await File.ReadAllLinesAsync(path, cancellationToken))
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[1].Length == 0 || !Enum.TryParse<DayOfWeek>(parts[0], true, out var day))
            {
                logger.LogWarning(
                    "This line in {File} is ignored because it is not written as \"Monday: theme\": {Line}",
                    WeekdayThemes,
                    line);
            }
            else if (day == date.DayOfWeek)
            {
                themes.Add(parts[1]);
            }
        }

        return themes.Count == 0 ? null : themes[date.DayNumber / 7 % themes.Count];
    }

    public async Task<string> ReadAsync(string fileName, CancellationToken cancellationToken)
    {
        var path = GetPath(fileName);
        var prompt = File.Exists(path)
            ? (await File.ReadAllTextAsync(path, cancellationToken)).Trim()
            : "";

        return prompt.Length > 0
            ? prompt
            : throw new InvalidOperationException($"The instruction file '{path}' is missing or empty.");
    }
}
