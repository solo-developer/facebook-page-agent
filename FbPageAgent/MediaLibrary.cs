using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>Finds and describes the images and videos that can accompany a post.</summary>
public sealed class MediaLibrary(IOptionsMonitor<AgentOptions> options)
{
    private static readonly Dictionary<string, string> ContentTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".mp4"] = "video/mp4",
            [".mov"] = "video/quicktime"
        };

    private AgentOptions Settings => options.CurrentValue;

    public static bool IsVideo(string path) =>
        GetContentType(path).StartsWith("video/", StringComparison.Ordinal);

    public static string GetContentType(string path) => ContentTypes[Path.GetExtension(path)];

    /// <summary>
    /// Returns null for a text-only post, or the file that follows <paramref name="lastFileName"/>
    /// in name order, starting again from the first file at the end of the list.
    /// </summary>
    public string? PickNext(string? lastFileName)
    {
        var directory = AgentOptions.ResolveDirectory(Settings.MediaDirectory);
        if (!Directory.Exists(directory) || Random.Shared.NextDouble() >= Settings.MediaProbability)
        {
            return null;
        }

        var files = Directory.EnumerateFiles(directory)
            .Where(file => ContentTypes.ContainsKey(Path.GetExtension(file)))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return files.FirstOrDefault(file =>
                   StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(file), lastFileName) > 0)
               ?? files.FirstOrDefault();
    }

    /// <summary>Reads the optional description stored next to the media, e.g. "photo.jpg.txt".</summary>
    public static async Task<string?> ReadDescriptionAsync(
        string mediaPath,
        CancellationToken cancellationToken)
    {
        var descriptionPath = mediaPath + ".txt";
        if (!File.Exists(descriptionPath))
        {
            return null;
        }

        var description = (await File.ReadAllTextAsync(descriptionPath, cancellationToken)).Trim();
        return description.Length == 0 ? null : description;
    }
}
