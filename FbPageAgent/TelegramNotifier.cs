using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FbPageAgent;

/// <summary>Sends alerts to the Page owner through a Telegram bot.</summary>
public sealed partial class TelegramNotifier(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<TelegramNotifier> logger)
{
    // Telegram accepts at most 4,096 characters.
    private const int MaxLength = 4000;

    private string? BotToken => configuration["Telegram:BotToken"]?.Trim();
    private string? ChatId => configuration["Telegram:ChatId"]?.Trim();

    public bool IsConfigured => !string.IsNullOrEmpty(BotToken) && !string.IsNullOrEmpty(ChatId);

    /// <summary>Sends an alert if Telegram is set up. A failure is logged and never stops the agent.</summary>
    public async Task AlertAsync(string text, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            return;
        }

        try
        {
            await SendAsync(text, cancellationToken);
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("The Telegram alert could not be sent: {Reason}", exception.Message);
            }
        }
    }

    /// <summary>Sends a message, and throws if Telegram does not accept it.</summary>
    public async Task SendAsync(string text, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "Telegram alerts are off. Set both Telegram:BotToken and Telegram:ChatId.");
        }

        if (!TokenFormat().IsMatch(BotToken!))
        {
            throw new InvalidOperationException("Telegram:BotToken does not look like a bot token.");
        }

        // The URL contains the token, so it must never appear in a log or an error message.
        using var response = await httpClient.PostAsJsonAsync(
            $"https://api.telegram.org/bot{BotToken}/sendMessage",
            new
            {
                chat_id = ChatId,
                text = text.Length > MaxLength ? text[..MaxLength] + "..." : text,
                link_preview_options = new { is_disabled = true }
            },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException(
                $"Telegram answered with HTTP {(int)response.StatusCode}: {ReadError(body)}");
        }
    }

    private static string ReadError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.GetProperty("description").ToString();
        }
        catch (Exception exception) when (exception is
            JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "no details given";
        }
    }

    [GeneratedRegex(@"^\d+:[A-Za-z0-9_-]+$")]
    private static partial Regex TokenFormat();
}
