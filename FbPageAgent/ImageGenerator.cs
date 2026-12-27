using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>Creates an image that illustrates a finished post.</summary>
public sealed class ImageGenerator(
    AiClient aiClient,
    IOptionsMonitor<AgentOptions> options,
    PromptLibrary prompts)
{
    // Cloudflare's FLUX model accepts at most 2,048 characters.
    private const int MaxPromptLength = 2000;
    private const string ApiKeyName = "Ai:ImageApiKey";

    private AgentOptions Settings => options.CurrentValue;

    /// <returns>The path of the saved image.</returns>
    public async Task<string> CreateAsync(string postText, CancellationToken cancellationToken)
    {
        // Image models follow a short scene description much better than a full post.
        var scene = await aiClient.CompleteAsync(
            await prompts.ReadAsync(PromptLibrary.CreateImage, cancellationToken),
            $"The post:\n{postText}",
            cancellationToken);
        if (scene.Length > MaxPromptLength)
        {
            scene = scene[..MaxPromptLength];
        }

        using var response = Settings.ImageProvider == ImageProvider.Cloudflare
            ? await RequestFromCloudflareAsync(scene, cancellationToken)
            : await RequestFromOpenAiAsync(scene, cancellationToken);

        var image = ReadImage(response.RootElement);
        var directory = Path.Combine(AgentOptions.ResolveDirectory(Settings.DataDirectory), "images");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(
            directory,
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}{GetExtension(image)}");
        await File.WriteAllBytesAsync(path, image, cancellationToken);
        return path;
    }

    private Task<JsonDocument> RequestFromCloudflareAsync(string scene, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Settings.CloudflareAccountId))
        {
            throw new InvalidOperationException("Agent:CloudflareAccountId is missing.");
        }

        return aiClient.PostAsync(
            "https://api.cloudflare.com/client/v4/accounts/" +
            $"{Uri.EscapeDataString(Settings.CloudflareAccountId.Trim())}/ai/run/{Settings.ImageModel}",
            ApiKeyName,
            new { prompt = scene },
            cancellationToken);
    }

    private Task<JsonDocument> RequestFromOpenAiAsync(string scene, CancellationToken cancellationToken) =>
        aiClient.PostAsync(
            "https://api.openai.com/v1/images/generations",
            ApiKeyName,
            new
            {
                model = Settings.ImageModel,
                prompt = scene,
                size = Settings.ImageSize,
                quality = Settings.ImageQuality,
                output_format = "jpeg"
            },
            cancellationToken);

    private byte[] ReadImage(JsonElement response)
    {
        try
        {
            var image = Settings.ImageProvider == ImageProvider.Cloudflare
                ? response.GetProperty("result").GetProperty("image")
                : response.GetProperty("data")[0].GetProperty("b64_json");
            return image.GetBytesFromBase64();
        }
        catch (Exception exception) when (exception is
            KeyNotFoundException or InvalidOperationException or
            IndexOutOfRangeException or FormatException)
        {
            throw new InvalidOperationException("The AI provider did not return an image.", exception);
        }
    }

    /// <summary>Checks the actual bytes, because providers do not state the format.</summary>
    private static string GetExtension(ReadOnlySpan<byte> image)
    {
        if (image.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return ".jpg";
        }

        return image.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])
            ? ".png"
            : throw new InvalidOperationException("The AI provider returned an image that is not JPEG or PNG.");
    }
}
