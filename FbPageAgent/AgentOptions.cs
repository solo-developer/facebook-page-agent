namespace FbPageAgent;

public enum ImageProvider
{
    Cloudflare,
    OpenAi
}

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

    /// <summary>How long before DailyPostTime the draft is written, leaving time for retries and review.</summary>
    public int DraftLeadMinutes { get; set; } = 120;

    /// <summary>Attempts allowed for each of the two steps: writing the draft and publishing it.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>Delay before the first retry. It doubles after every further failure, up to an hour.</summary>
    public int RetryDelayMinutes { get; set; } = 5;

    /// <summary>Send a Telegram message for every published post, not only when something goes wrong.</summary>
    public bool AlertWhenPublished { get; set; } = true;

    /// <summary>How many of the latest posts a new draft must differ from. All posts stay on record.</summary>
    public int HistorySize { get; set; } = 365;

    /// <summary>Read the reactions, comments, and shares of recent posts, and favor topics that did well.</summary>
    public bool LearnFromEngagement { get; set; } = true;

    /// <summary>Days to keep generated images. 0 keeps them forever.</summary>
    public int ImageRetentionDays { get; set; } = 30;

    /// <summary>Send the selected image to the AI provider. Turn off for models without vision.</summary>
    public bool SendImagesToAi { get; set; } = true;

    /// <summary>Folder with the editable AI instructions.</summary>
    public string PromptsDirectory { get; set; } = "Prompts";

    /// <summary>Any chat completions endpoint that uses the OpenAI format. The default is Gemini.</summary>
    public string TextEndpoint { get; set; } =
        "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions";
    public string TextModel { get; set; } = "gemini-helium";

    /// <summary>Used when TextModel is overloaded or out of quota. Empty turns this off.</summary>
    public string FallbackTextModel { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>How long TextModel may take before the fallback is used.</summary>
    public int TextTimeoutSeconds { get; set; } = 60;

    /// <summary>Create an image for posts that have no file from the media folder.</summary>
    public bool GenerateImages { get; set; } = true;

    public ImageProvider ImageProvider { get; set; } = ImageProvider.Cloudflare;
    public string ImageModel { get; set; } = "@cf/black-forest-labs/flux-1-schnell";
    public string CloudflareAccountId { get; set; } = "";

    /// <summary>Used by OpenAI only. FLUX on Cloudflare always chooses its own size.</summary>
    public string ImageSize { get; set; } = "1536x1024";
    public string ImageQuality { get; set; } = "medium";

    public string FacebookPageId { get; set; } = "";
    public string FacebookGraphApiVersion { get; set; } = "v24.0";

    public static string ResolveDirectory(string path) =>
        Path.IsPathRooted(path)
            ? path
            : Path.Combine(AppContext.BaseDirectory, path);
}
