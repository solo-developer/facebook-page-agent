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
builder.Services.AddHttpClient<AiClient>(client =>
    client.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddTransient<PostGenerator>();
builder.Services.AddTransient<ImageGenerator>();
builder.Services.AddHttpClient<FacebookPublisher>(client =>
    client.Timeout = TimeSpan.FromMinutes(30));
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
    var draft = await host.Services.GetRequiredService<PostGenerator>().GenerateAsync(
        mediaPath,
        [.. state.RecentTopics(settings.HistorySize)],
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
    }

    Console.WriteLine($"{state.History.Count} post(s) on record.");
    return;
}

await host.RunAsync();
