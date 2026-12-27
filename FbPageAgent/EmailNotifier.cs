using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace FbPageAgent;

/// <summary>Emails finished drafts, published posts, and problems to the configured receivers.</summary>
public sealed class EmailNotifier(IOptionsMonitor<EmailOptions> options, ILogger<EmailNotifier> logger)
{
    private const long MaxAttachmentBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(60);

    public bool IsEnabled => options.CurrentValue.Enabled;

    /// <summary>Sends an email if email is turned on. A failure is logged and never stops the agent.</summary>
    /// <param name="mediaPath">Image to attach. Videos and very large files are left out.</param>
    public async Task NotifyAsync(
        string subject,
        string body,
        string? mediaPath,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return;
        }

        try
        {
            await SendAsync(subject, body, mediaPath, cancellationToken);
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("The email \"{Subject}\" could not be sent: {Reason}", subject, exception.Message);
            }
        }
    }

    /// <summary>Sends an email even if email is turned off, and throws if the server does not accept it.</summary>
    public async Task SendAsync(
        string subject,
        string body,
        string? mediaPath,
        CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        using var message = CreateMessage(settings, subject, body, mediaPath);

        using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeLimit.CancelAfter(TimeLimit);
        try
        {
            using var client = new SmtpClient();
            var needsSignIn = !string.IsNullOrWhiteSpace(settings.UserName);

            // With a password, encryption is required, so it can never be sent in the clear.
            var security = settings.SmtpPort == 465
                ? SecureSocketOptions.SslOnConnect
                : needsSignIn ? SecureSocketOptions.StartTls : SecureSocketOptions.StartTlsWhenAvailable;
            await client.ConnectAsync(settings.SmtpHost.Trim(), settings.SmtpPort, security, timeLimit.Token);
            if (needsSignIn)
            {
                await client.AuthenticateAsync(
                    settings.UserName.Trim(),
                    settings.Password.Trim(),
                    timeLimit.Token);
            }

            await client.SendAsync(message, timeLimit.Token);
            await client.DisconnectAsync(true, timeLimit.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The mail server did not finish within {TimeLimit.TotalSeconds:0} seconds.",
                exception);
        }
    }

    private static MimeMessage CreateMessage(
        EmailOptions settings,
        string subject,
        string body,
        string? mediaPath)
    {
        if (string.IsNullOrWhiteSpace(settings.SmtpHost))
        {
            throw new InvalidOperationException("Email:SmtpHost is missing.");
        }

        if (!string.IsNullOrWhiteSpace(settings.UserName) && string.IsNullOrWhiteSpace(settings.Password))
        {
            throw new InvalidOperationException(
                "Email:Password is missing. Set it in User Secrets or the Email__Password environment variable.");
        }

        var message = new MimeMessage { Subject = subject };
        message.From.Add(new MailboxAddress(
            settings.FromName,
            ParseAddress(string.IsNullOrWhiteSpace(settings.From) ? settings.UserName : settings.From, "Email:From")));
        foreach (var receiver in settings.To.Where(address => !string.IsNullOrWhiteSpace(address)))
        {
            message.To.Add(new MailboxAddress(null, ParseAddress(receiver, "Email:To")));
        }

        if (message.To.Count == 0)
        {
            throw new InvalidOperationException("Email:To needs at least one receiver.");
        }

        var content = new BodyBuilder { TextBody = body };
        if (mediaPath is not null &&
            !MediaLibrary.IsVideo(mediaPath) &&
            new FileInfo(mediaPath) is { Exists: true, Length: <= MaxAttachmentBytes })
        {
            content.Attachments.Add(mediaPath);
        }

        message.Body = content.ToMessageBody();
        return message;
    }

    private static string ParseAddress(string address, string setting) =>
        MailboxAddress.TryParse(address, out var mailbox) && mailbox.Address.Contains('@')
            ? mailbox.Address
            : throw new InvalidOperationException($"{setting} is not a valid email address: '{address}'.");
}
