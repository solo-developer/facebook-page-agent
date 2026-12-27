using System.Text;
using FbPageAgent;
using Microsoft.Extensions.Options;

// Settings always come from the folder of the executable, wherever the command is run from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Services.Configure<AgentOptions>(
    builder.Configuration.GetSection(AgentOptions.SectionName));
builder.Services.Configure<EmailOptions>(
    builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.AddHttpClient<AiClient>(client =>
    client.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddTransient<PostGenerator>();
builder.Services.AddTransient<ImageGenerator>();
builder.Services.AddHttpClient<FacebookPublisher>(client =>
    client.Timeout = TimeSpan.FromMinutes(30));
// These request URLs contain a token, so the HTTP client must not log them.
builder.Services.AddHttpClient<EngagementReader>(client =>
    client.Timeout = TimeSpan.FromSeconds(30)).RemoveAllLoggers();
builder.Services.AddHttpClient<TelegramNotifier>(client =>
    client.Timeout = TimeSpan.FromSeconds(30)).RemoveAllLoggers();
builder.Services.AddSingleton<EmailNotifier>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PostSchedule>();
builder.Services.AddSingleton<PostStateStore>();
builder.Services.AddSingleton<MediaLibrary>();
builder.Services.AddSingleton<PromptLibrary>();
builder.Services.AddTransient<ReviewCommand>();

builder.Services.AddWindowsService(options => options.ServiceName = "FbPageAgent");

using var host = builder.Build();
if (args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase))
{
    Console.OutputEncoding = Encoding.UTF8;
    var state = await host.Services.GetRequiredService<PostStateStore>().ReadAsync(CancellationToken.None);
    var mediaPath = host.Services.GetRequiredService<MediaLibrary>().PickNext(state.LastMediaFile);
    var settings = host.Services.GetRequiredService<IOptions<AgentOptions>>().Value;
    var today = DateOnly.FromDateTime(host.Services.GetRequiredService<PostSchedule>().LocalNow);
    var draft = await host.Services.GetRequiredService<PostGenerator>().GenerateAsync(
        today,
        mediaPath,
        [.. state.RecentTopics(settings.HistorySize)],
        settings.LearnFromEngagement ? state.PopularTopics(today) : [],
        CancellationToken.None);
    Console.WriteLine($"Media: {mediaPath ?? "none selected"}");
    Console.WriteLine($"Topic: {draft.Topic}{Environment.NewLine}");
    Console.WriteLine(draft.Text);
    if (mediaPath is null && settings.GenerateImages)
    {
        Console.WriteLine($"{Environment.NewLine}Creating the image. This can take a minute or two...");
        try
        {
            var imagePath = await host.Services.GetRequiredService<ImageGenerator>()
                .CreateAsync(draft.Text, CancellationToken.None);
            Console.WriteLine($"Image: {imagePath}");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"The image could not be created: {exception.Message}");
        }
    }

    return;
}

if (args.Contains("--test-alert", StringComparer.OrdinalIgnoreCase))
{
    try
    {
        await host.Services.GetRequiredService<TelegramNotifier>().SendAsync(
            "Test alert from the Facebook Page agent. Alerts are working.",
            CancellationToken.None);
        Console.WriteLine("The test alert was sent. Check Telegram.");
    }
    catch (Exception exception)
    {
        Console.WriteLine($"The test alert could not be sent: {exception.Message}");
        Environment.ExitCode = 1;
    }

    return;
}

if (args.Contains("--test-email", StringComparer.OrdinalIgnoreCase))
{
    try
    {
        var email = host.Services.GetRequiredService<EmailNotifier>();
        await email.SendAsync(
            "Test email from the Facebook Page agent",
            "The email settings are working.",
            null,
            CancellationToken.None);
        Console.WriteLine("The test email was sent. Check the inbox of each receiver.");
        if (!email.IsEnabled)
        {
            Console.WriteLine("Email is still turned off. Set Email:Enabled to true to get drafts, posts, and problems.");
        }
    }
    catch (Exception exception)
    {
        Console.WriteLine($"The test email could not be sent: {exception.Message}");
        Environment.ExitCode = 1;
    }

    return;
}

if (args.Contains("--review", StringComparer.OrdinalIgnoreCase))
{
    Console.OutputEncoding = Encoding.UTF8;
    await host.Services.GetRequiredService<ReviewCommand>().RunAsync(CancellationToken.None);
    return;
}

if (args.Contains("--history", StringComparer.OrdinalIgnoreCase))
{
    Console.OutputEncoding = Encoding.UTF8;
    var state = await host.Services.GetRequiredService<PostStateStore>().ReadAsync(CancellationToken.None);
    foreach (var post in state.History)
    {
        var media = post.MediaFile is null ? "" : $" [{post.MediaFile}]";
        Console.WriteLine($"{post.Date:yyyy-MM-dd}  {post.Topic ?? post.Text.ReplaceLineEndings(" ")}{media}");
        if (post.PostId is not null)
        {
            var numbers = post.Engagement is { } engagement
                ? $"{engagement.Reactions} reactions, {engagement.Comments?.ToString() ?? "unknown"} comments, " +
                  $"{engagement.Shares} shares"
                : "not measured yet";
            Console.WriteLine($"            https://www.facebook.com/{post.PostId}  ({numbers})");
        }
    }

    if (state.EngagementProblem is not null)
    {
        Console.WriteLine($"Not all reactions and comments could be read: {state.EngagementProblem}");
    }

    Console.WriteLine($"{state.History.Count} post(s) on record.");
    return;
}

await host.RunAsync();
