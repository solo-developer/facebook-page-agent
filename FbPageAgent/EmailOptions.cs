namespace FbPageAgent;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Send an email for every finished draft, every published post, and every problem.</summary>
    public bool Enabled { get; set; }

    public string SmtpHost { get; set; } = "";

    /// <summary>465 uses TLS from the start. Other ports switch to TLS with STARTTLS.</summary>
    public int SmtpPort { get; set; } = 587;

    /// <summary>Empty for a server that needs no sign-in.</summary>
    public string UserName { get; set; } = "";

    /// <summary>Belongs in User Secrets or the Email__Password environment variable, not in appsettings.json.</summary>
    public string Password { get; set; } = "";

    /// <summary>Sender address. Empty means UserName.</summary>
    public string From { get; set; } = "";
    public string FromName { get; set; } = "Facebook Page Agent";

    /// <summary>Everyone who receives the emails.</summary>
    public string[] To { get; set; } = [];
}
