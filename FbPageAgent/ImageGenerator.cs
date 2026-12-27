using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>Creates an image that illustrates a finished post.</summary>
public sealed class ImageGenerator(
    OpenAiClient openAiClient,
    IOptions<AgentOptions> options,
    PromptLibrary prompts)
{
    private readonly AgentOptions _options = options.Value;

    /// <returns>The path of the saved image.</returns>
    public async Task<string> CreateAsync(string postText, CancellationToken cancellationToken)
    {
        var instructions = await prompts.ReadAsync(PromptLibrary.CreateImage, cancellationToken);
        using var document = await openAiClient.PostAsync(
            _options.OpenAiImageEndpoint,
            new
            {
                model = _options.OpenAiImageModel,
                prompt = $"{instructions}\n\nThe post:\n{postText}",
                size = _options.ImageSize,
                quality = _options.ImageQuality,
                output_format = "jpeg"
            },
            cancellationToken);

        var image = ReadImage(document.RootElement);
        var directory = Path.Combine(AgentOptions.ResolveDirectory(_options.DataDirectory), "images");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(
            directory,
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}{GetExtension(image)}");
        await File.WriteAllBytesAsync(path, image, cancellationToken);
        return path;
    }

    private static byte[] ReadImage(JsonElement response)
    {
        try
        {
            return response.GetProperty("data")[0].GetProperty("b64_json").GetBytesFromBase64();
        }
        catch (Exception exception) when (exception is
            KeyNotFoundException or InvalidOperationException or
            IndexOutOfRangeException or FormatException)
        {
            throw new InvalidOperationException("The AI provider did not return an image.", exception);
        }
    }

    /// <summary>Checks the actual bytes, because a compatible provider may ignore output_format.</summary>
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
