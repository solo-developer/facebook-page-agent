using System.Text;
using FbPageAgent;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<AgentOptions>(
    builder.Configuration.GetSection(AgentOptions.SectionName));
builder.Services.AddHttpClient<PostGenerator>();
builder.Services.AddHttpClient<FacebookPublisher>(client =>
    client.Timeout = TimeSpan.FromMinutes(30));
builder.Services.AddHostedService<Worker>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PostSchedule>();
builder.Services.AddSingleton<PostStateStore>();
builder.Services.AddSingleton<MediaLibrary>();
builder.Services.AddTransient<ReviewCommand>();

builder.Services.AddWindowsService(options => options.ServiceName = "FbPageAgent");

using var host = builder.Build();
if (args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase))
{
    Console.OutputEncoding = Encoding.UTF8;
    var state = await host.Services.GetRequiredService<PostStateStore>().ReadAsync(CancellationToken.None);
    var mediaPath = host.Services.GetRequiredService<MediaLibrary>().PickNext(state.LastMediaFile);
    var draft = await host.Services.GetRequiredService<PostGenerator>().GenerateAsync(
        mediaPath,
        [.. state.History.Select(post => post.Text)],
        CancellationToken.None);
    Console.WriteLine($"Media: {mediaPath ?? "none (text only)"}{Environment.NewLine}");
    Console.WriteLine(draft);
    return;
}

if (args.Contains("--review", StringComparer.OrdinalIgnoreCase))
{
    Console.OutputEncoding = Encoding.UTF8;
    await host.Services.GetRequiredService<ReviewCommand>().RunAsync(CancellationToken.None);
    return;
}

await host.RunAsync();
