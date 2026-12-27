namespace FbPageAgent;

public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    public string DailyPostTime { get; set; } = "09:00";
    public string TimeZoneId { get; set; } = "";
    public string DataDirectory { get; set; } = "data";
    public string MediaDirectory { get; set; } = "Media";
    public double MediaProbability { get; set; } = 0.5;

    /// <summary>When true, a draft is published only after it is approved with --review.</summary>
    public bool RequireApproval { get; set; } = true;

    /// <summary>How long before DailyPostTime the draft is written when approval is required.</summary>
    public int DraftLeadMinutes { get; set; } = 120;

    /// <summary>Attempts allowed for each of the two steps: writing the draft and publishing it.</summary>
    public int MaxAttempts { get; set; } = 4;

    /// <summary>Delay before the first retry. It doubles after every further failure.</summary>
    public int RetryDelayMinutes { get; set; } = 5;

    /// <summary>How many of the latest posts a new draft must differ from. All posts stay on record.</summary>
    public int HistorySize { get; set; } = 365;

    /// <summary>Send the selected image to the AI provider. Turn off for models without vision.</summary>
    public bool SendImagesToAi { get; set; } = true;

    /// <summary>Folder with the editable AI instructions.</summary>
    public string PromptsDirectory { get; set; } = "Prompts";

    public string OpenAiEndpoint { get; set; } =
        "https://api.openai.com/v1/chat/completions";
    public string OpenAiModel { get; set; } = "gpt-6-luna";

    /// <summary>Create an image for posts that have no file from the media folder.</summary>
    public bool GenerateImages { get; set; } = true;

    public string OpenAiImageEndpoint { get; set; } =
        "https://api.openai.com/v1/images/generations";
    public string OpenAiImageModel { get; set; } = "gpt-image-2.6-flare";
    public string ImageSize { get; set; } = "1536x1024";
    public string ImageQuality { get; set; } = "medium";

    public string FacebookPageId { get; set; } = "";
    public string FacebookGraphApiVersion { get; set; } = "v24.0";

    public static string ResolveDirectory(string path) =>
        Path.IsPathRooted(path)
            ? path
            : Path.Combine(AppContext.BaseDirectory, path);
}
