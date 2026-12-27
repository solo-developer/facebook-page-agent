# Facebook Page Agent

A .NET 10 worker that writes one practical technology post each day and publishes it to a Facebook Page, either directly or after your approval. It runs as a Windows service or as a console app. Posts can include an AI-generated image, or your own images and videos. Media is uploaded directly to Meta, so the files do not need public URLs.

## Configure

1. Create a Meta app and obtain a **Page access token** with the permissions required to publish to your Page, including `pages_manage_posts`. Keep the token private.
2. Set `Agent:FacebookPageId` in `FbPageAgent\appsettings.json` before publishing, or in `appsettings.json` beside the published executable.
3. Save the three keys in User Secrets, which are stored outside the repository. Each command asks for the value:

   ```powershell
   dotnet user-secrets set "Facebook:PageAccessToken" (Read-Host "Page token") --project FbPageAgent | Out-Null
   dotnet user-secrets set "Ai:TextApiKey" (Read-Host "Gemini key") --project FbPageAgent | Out-Null
   dotnet user-secrets set "Ai:ImageApiKey" (Read-Host "Cloudflare token") --project FbPageAgent | Out-Null
   ```

   They are used by `dotnet run` and Visual Studio, and the installer copies them to the service. Do not put keys in `appsettings.json` or commit them.
4. Adjust `Agent:DailyPostTime` (24-hour `HH:mm`), `Agent:TimeZoneId` (empty means the computer's local time zone), and `Agent:MediaProbability` in `FbPageAgent\appsettings.json`. The other settings are listed under [Settings](#settings). Changes to the `appsettings.json` beside the running executable apply within about 30 seconds, without a restart or republish. Only `DataDirectory` needs a restart.
5. Optionally add `.jpg`, `.jpeg`, `.png`, `.mp4`, or `.mov` files to a `Media` folder beside the published executable (create the folder if needed). Alternatively, set `Agent:MediaDirectory` to an absolute path. When media is selected, the service rotates through the files in name order.

   The post is written to match the selected file. Images are sent to the AI provider so it can see them. Videos are not, so describe each one in a text file named after it, for example `demo.mp4.txt`. Descriptions also work for images.

6. Set `Agent:CloudflareAccountId` for image generation, or set `Agent:GenerateImages` to `false` to turn it off.
7. Optionally set up [email](#email) and [Telegram alerts](#telegram-alerts).

### Email

The agent can email every finished draft and every published post, with the image attached. It also emails you when something goes wrong, for example when a key stops working. Set it up in the `Email` section of `FbPageAgent\appsettings.json`:

```json
"Email": {
  "Enabled": true,
  "SmtpHost": "smtp.gmail.com",
  "SmtpPort": 587,
  "UserName": "sender@example.com",
  "From": "",
  "FromName": "Facebook Page Agent",
  "To": [ "first@example.com", "second@example.com" ]
}
```

| Setting | Meaning |
| --- | --- |
| `Enabled` | `true` sends emails, `false` sends none. |
| `SmtpHost`, `SmtpPort` | The mail server. Use port 587 (STARTTLS) or 465 (TLS). |
| `UserName` | The account that signs in to the mail server. Leave it empty if the server needs no sign-in. |
| `From`, `FromName` | The sender that receivers see. An empty `From` means `UserName`. |
| `To` | One or more receivers. They can see each other's addresses. |

The password is a secret, so save it in User Secrets instead of `appsettings.json`, and then send a test:

```powershell
dotnet user-secrets set "Email:Password" (Read-Host "Email password") --project FbPageAgent | Out-Null
dotnet run --project FbPageAgent -- --test-email
```

Gmail does not accept your normal password here. Turn on 2-Step Verification and create an [app password](https://myaccount.google.com/apppasswords).

If the service is already installed, [update it](#install-the-windows-service) so that it gets the password. An email that cannot be sent is logged and not retried. It never stops a post from being published. The agent cannot send anything while the computer is off or the service is stopped, so a day without any email can also mean a problem.

### Telegram alerts

The bot token and chat ID are kept in User Secrets, not in `appsettings.json`. The agent can message you when a post is published and when something goes wrong, for example when a key stops working. To set it up:

1. In Telegram, message [@BotFather](https://t.me/BotFather), send `/newbot`, and follow the steps to get a bot token.
2. Open your new bot and send it any message. A bot cannot write to you first.
3. Get your chat ID:

   ```powershell
   $token = Read-Host "Bot token"
   (Invoke-RestMethod "https://api.telegram.org/bot$token/getUpdates").result.message.chat.id
   ```

4. Save both values and send a test alert:

   ```powershell
   dotnet user-secrets set "Telegram:BotToken" $token --project FbPageAgent | Out-Null
   dotnet user-secrets set "Telegram:ChatId" (Read-Host "Chat ID") --project FbPageAgent | Out-Null
   dotnet run --project FbPageAgent -- --test-alert
   ```

5. If the service is already installed, [update it](#install-the-windows-service) so that it gets the new values.

Set `Agent:AlertWhenPublished` to `false` to hear only about problems. The agent cannot send alerts while the computer is off or the service is stopped, so a day without any message can also mean a problem.

### AI providers

The defaults have free tiers:

| Job | Provider | Where to get the key |
| --- | --- | --- |
| Text | Google Gemini | [Google AI Studio](https://aistudio.google.com/apikey) |
| Images | Cloudflare Workers AI | [Workers AI](https://dash.cloudflare.com/?to=/:account/ai/workers-ai) > **Use REST API**, which also shows the account ID |

On the free tier, Google may use the content you send to improve its products. That includes your instructions, post history, and any photos from the `Media` folder. Set `Agent:SendImagesToAi` to `false` to keep photos private until they are published.

Text works with any provider that offers an OpenAI-compatible chat completions endpoint: set `Agent:TextEndpoint`, `Agent:TextModel`, `Agent:FallbackTextModel`, and the `Ai:TextApiKey` secret. To create images with OpenAI, set `Agent:ImageProvider` to `OpenAi`, `Agent:ImageModel` to an OpenAI image model such as `gpt-image-2.6-flare`, and the `Ai:ImageApiKey` secret to an OpenAI key.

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
| `DraftLeadMinutes` | `120` | How long before `DailyPostTime` the draft is written, so there is time for retries and review. Never earlier than midnight. |
| `MaxAttempts` | `10` | Attempts allowed for writing the draft, and again for publishing it. With the default delays, they are spread over about six hours. Images get at most 4. |
| `RetryDelayMinutes` | `5` | Delay before the first retry. It doubles after each further failure, up to 60 minutes. |
| `AlertWhenPublished` | `true` | Send a Telegram message for each published post. Problems are always sent. This does not affect email. |
| `HistorySize` | `365` | Number of recent posts that a new draft must differ from. `0` turns this off. |
| `SendImagesToAi` | `true` | Send the selected image to the AI provider. |
| `GenerateImages` | `true` | Create an AI image for each post that has no file from the `Media` folder. |
| `FallbackTextModel` | `gemini-3.5-flash-lite` | Used when `TextModel` is overloaded, out of quota, or too slow. Empty turns this off. |
| `TextTimeoutSeconds` | `60` | How long `TextModel` may take before the fallback is used. |
| `ImageProvider` | `Cloudflare` | `Cloudflare` or `OpenAi`. |
| `ImageModel` | `@cf/black-forest-labs/flux-1-schnell` | Model that creates the images. |
| `ImageSize`, `ImageQuality` | `1536x1024`, `medium` | Used by OpenAI only. |

## Test

From the repository root:

```powershell
dotnet run --project FbPageAgent -- --dry-run
```

`--dry-run` asks the AI provider for a draft and prints it; it does **not** publish to Facebook or save the draft. If the draft needs a generated image, one is created and saved in `data\images`.

## Review the daily draft

With a posting time of 09:00, the draft is written at 07:00. If `Agent:RequireApproval` is `true`, it is published at 09:00 only if you have approved it. If it is `false`, it is published at 09:00 unless you change or skip it first. To review it, run this from the folder that contains the published executable:

```powershell
.\FbPageAgent.exe --review
```

You can approve the draft, edit the text in Notepad, ask for a different draft, view or remove the media, ask for a new AI image, or skip the day. A draft approved after the posting time is published within about 30 seconds. If approval is required, a draft that is not approved by midnight is dropped.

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

The service needs the .NET 10 runtime. Choose a permanent folder without spaces in its path, outside the repository. In an elevated PowerShell window, from the repository root:

```powershell
$dir = "D:\FbPageAgentService"
dotnet publish FbPageAgent -c Release -o $dir
powershell -ExecutionPolicy Bypass -File .\install-service.ps1 -InstallDir $dir
```

The script creates the service, gives it the keys from User Secrets, and starts it. The service starts automatically with Windows and runs under its own limited account, which can write only to the `data` folder.

To update the service or change a key, run `Stop-Service FbPageAgent` and then the same commands. Publishing can replace the installed `appsettings.json` and `Prompts` files when the project's copies are newer, so make lasting changes in the project too. The `data` folder is kept.

To remove the service, run `Stop-Service FbPageAgent` and then `sc.exe delete FbPageAgent`. Logs are in Windows Event Viewer under **Windows Logs > Application**, with the source `FbPageAgent`.

## Safety and behavior

- The agent publishes at most one post per calendar day.
- Failed attempts are retried automatically. After the last attempt the agent gives up for the day; fix the cause and run `--review` to try again. `--review` can also start a waiting retry immediately. Retries stop at midnight.
- If an image cannot be created after four attempts, the post continues as text only.
- Generated images are kept in `data\images`. You can delete the ones that are no longer waiting to be published.
- If the connection fails before Facebook confirms a post, the post may already be on the Page. The agent does not retry in that case, to avoid a duplicate. Check the Page, then run `--review` if the post is missing.
- AI-generated posts can be inaccurate. With `RequireApproval` set to `false`, nobody checks a post before it is public.
- The AI judges whether two posts are too similar, so it can miss one. Use the review step to replace a draft that feels repetitive.
- The Page token must be valid and authorized for the target Page. Meta may require app review or business verification for the permissions and token setup you use.
