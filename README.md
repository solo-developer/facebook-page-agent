# Facebook Page Agent

A .NET 10 worker that writes one practical technology post each day and publishes it to a Facebook Page, either directly or after your approval. It runs as a Windows service or as a console app. Posts can include an AI-generated image, or your own images and videos. Media is uploaded directly to Meta, so the files do not need public URLs.

## Configure

1. Create a Meta app and obtain a **Page access token** with the permissions required to publish to your Page, including `pages_manage_posts`. Keep the token private.
2. Set `Agent:FacebookPageId` in `FbPageAgent\appsettings.json` before publishing, or in `appsettings.json` beside the published executable.
3. Set the secrets in an elevated PowerShell window. Machine-level environment variables are read by the service at startup:

   ```powershell
   [Environment]::SetEnvironmentVariable("Facebook__PageAccessToken", "YOUR_PAGE_ACCESS_TOKEN", "Machine")
   [Environment]::SetEnvironmentVariable("Ai__TextApiKey", "YOUR_GEMINI_API_KEY", "Machine")
   [Environment]::SetEnvironmentVariable("Ai__ImageApiKey", "YOUR_CLOUDFLARE_API_TOKEN", "Machine")
   ```

   Restrict access to the computer and service account; do not put tokens in `appsettings.json` or commit them.
4. Adjust `Agent:DailyPostTime` (24-hour `HH:mm`), `Agent:TimeZoneId` (empty means the computer's local time zone), and `Agent:MediaProbability` in `FbPageAgent\appsettings.json`. The other settings are listed under [Settings](#settings). Changes to the `appsettings.json` beside the running executable apply within about 30 seconds, without a restart or republish. Only `DataDirectory` needs a restart.
5. Optionally add `.jpg`, `.jpeg`, `.png`, `.mp4`, or `.mov` files to a `Media` folder beside the published executable (create the folder if needed). Alternatively, set `Agent:MediaDirectory` to an absolute path. When media is selected, the service rotates through the files in name order.

   The post is written to match the selected file. Images are sent to the AI provider so it can see them. Videos are not, so describe each one in a text file named after it, for example `demo.mp4.txt`. Descriptions also work for images.

6. Set `Agent:CloudflareAccountId` for image generation, or set `Agent:GenerateImages` to `false` to turn it off.

### AI providers

The defaults have free tiers:

| Job | Provider | Where to get the key |
| --- | --- | --- |
| Text | Google Gemini | [Google AI Studio](https://aistudio.google.com/apikey) |
| Images | Cloudflare Workers AI | [Workers AI](https://dash.cloudflare.com/?to=/:account/ai/workers-ai) > **Use REST API**, which also shows the account ID |

On the free tier, Google may use the content you send to improve its products. That includes your instructions, post history, and any photos from the `Media` folder. Set `Agent:SendImagesToAi` to `false` to keep photos private until they are published.

Text works with any provider that offers an OpenAI-compatible chat completions endpoint: set `Agent:TextEndpoint`, `Agent:TextModel`, `Agent:FallbackTextModel`, and the `Ai__TextApiKey` variable. To create images with OpenAI, set `Agent:ImageProvider` to `OpenAi`, `Agent:ImageModel` to an OpenAI image model such as `gpt-image-2.6-flare`, and `Ai__ImageApiKey` to an OpenAI key.

### AI instructions

The instructions sent to the AI are plain text files in the `Prompts` folder beside the executable:

| File | Purpose |
| --- | --- |
| `topics.txt` | What the page posts about |
| `write-post.txt` | Tone, length, language, and rules for the post text |
| `match-media.txt` | How the text should relate to a file from the `Media` folder |
| `create-image.txt` | Tells the text AI how to describe the image that will be generated |
| `check-repeats.txt` | What counts as repeating an earlier post |

Edit and save a file, and the change applies to the next draft. There is no need to republish or restart. Make lasting changes in `FbPageAgent\Prompts` too, because publishing replaces the deployed files when the project's copies are newer.

### Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `RequireApproval` | `false` | `false` publishes posts without review. `true` publishes only drafts approved with `--review`. |
| `DraftLeadMinutes` | `120` | How long before `DailyPostTime` the draft is written, so there is time to review it. Never earlier than midnight. |
| `MaxAttempts` | `4` | Attempts allowed for writing the draft, and again for publishing it. |
| `RetryDelayMinutes` | `5` | Delay before the first retry. It doubles after each further failure. |
| `HistorySize` | `365` | Number of recent posts that a new draft must differ from. `0` turns this off. |
| `SendImagesToAi` | `true` | Send the selected image to the AI provider. |
| `GenerateImages` | `true` | Create an AI image for each post that has no file from the `Media` folder. |
| `FallbackTextModel` | `gemini-3.5-flash-lite` | Used when `TextModel` is overloaded, out of quota, or too slow. Empty turns this off. |
| `TextTimeoutSeconds` | `60` | How long `TextModel` may take before the fallback is used. |
| `ImageProvider` | `Cloudflare` | `Cloudflare` or `OpenAi`. |
| `ImageModel` | `@cf/black-forest-labs/flux-1-schnell` | Model that creates the images. |
| `ImageSize`, `ImageQuality` | `1536x1024`, `medium` | Used by OpenAI only. |

## Test and publish

From the repository root:

```powershell
dotnet run --project FbPageAgent -- --dry-run
dotnet publish FbPageAgent -c Release -r win-x64 --self-contained true
```

`--dry-run` asks the AI provider for a draft and prints it; it does **not** publish to Facebook or save the draft. If the draft needs a generated image, one is created and saved in `data\images`.

## Review the daily draft

This applies when `Agent:RequireApproval` is `true`. With a posting time of 09:00, the draft is then ready at 07:00 and is published at 09:00 if you have approved it. Run this from the folder that contains the published executable:

```powershell
.\FbPageAgent.exe --review
```

You can approve the draft, edit the text in Notepad, ask for a different draft, view or remove the media, ask for a new AI image, or skip the day. A draft approved after the posting time is published within about 30 seconds. A draft that is not approved by midnight is dropped.

The service must be running, because it does the writing and publishing. If access to the `data` folder is denied, use an elevated PowerShell window.

## Avoid repeated content

The agent records the date, text, topic, and media file of every post it publishes. To list them, run:

```powershell
.\FbPageAgent.exe --history
```

Each new draft is compared with the recorded topics in a second AI request. A draft that repeats an earlier post is discarded and rewritten, up to three times. If all three repeat earlier posts, the agent drops the selected media file and writes a post without it, or treats it as a failed attempt if there was no media.

- Only posts published by this agent are recorded. Posts you add to the Page yourself are not.
- A draft that you edit during review is not checked again.
- The record is in `data\agent-state.json`. Back it up, and keep it when you move or reinstall the agent.

## Install the Windows service

Run the following in an elevated PowerShell window after publishing:

```powershell
$exe = (Resolve-Path ".\FbPageAgent\bin\Release\net10.0\win-x64\publish\FbPageAgent.exe").Path
New-Service -Name "FbPageAgent" -DisplayName "Facebook Page Agent" `
  -BinaryPathName "`"$exe`"" -StartupType Automatic
Start-Service -Name "FbPageAgent"
```

To stop or remove it, run `Stop-Service FbPageAgent` and then `sc.exe delete FbPageAgent` from an elevated shell. Service logs are available in Windows Event Viewer under **Windows Logs > Application**. Ensure the service account can read the media folder and write the app's `data` folder.

## Safety and behavior

- The agent publishes at most one post per calendar day.
- Failed attempts are retried automatically. After the last attempt the agent gives up for the day; fix the cause and run `--review` to try again.
- If an image cannot be created after the last attempt, the post continues as text only.
- Generated images are kept in `data\images`. You can delete the ones that are no longer waiting to be published.
- If the connection fails before Facebook confirms a post, the post may already be on the Page. The agent does not retry in that case, to avoid a duplicate. Check the Page, then run `--review` if the post is missing.
- AI-generated posts can be inaccurate. With `RequireApproval` set to `false`, nobody checks a post before it is public.
- The AI judges whether two posts are too similar, so it can miss one. Use the review step to replace a draft that feels repetitive.
- The Page token must be valid and authorized for the target Page. Meta may require app review or business verification for the permissions and token setup you use.
