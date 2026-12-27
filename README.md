# Facebook Page Agent

Writes one post a day for your Facebook Page with AI, adds an image, and publishes it at the time you choose. It runs in the background on a Windows computer.

- Posts are about the topics you choose, with a theme for each weekday, and each one is checked against your earlier posts to avoid repeats.
- The agent sees which posts get the most reactions, comments, and shares, and favors similar topics.
- Images are created by AI, or taken from your own photos and videos.
- Posts can go out automatically or wait for your approval.
- Email and Telegram messages can tell you about drafts, posts, and problems.
- The default AI services have free tiers.

**Contents:** [Set up](#set-up) · [Optional features](#optional-features) · [Everyday use](#everyday-use) · [Troubleshooting](#troubleshooting) · [Reference](#reference) · [Good to know](#good-to-know)

## Set up

You need:

- A Windows 10 or 11 computer that is on at the posting time, and an account with administrator rights
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- A Facebook Page that you manage
- A Google account and a Cloudflare account, both free

### 1. Get the code

Open PowerShell in the folder where you keep projects. With [Git](https://git-scm.com/downloads/win) installed, run:

```powershell
git clone https://github.com/solo-developer/facebook-page-agent.git
cd facebook-page-agent
```

Without Git, choose **Code > Download ZIP** on the [GitHub page](https://github.com/solo-developer/facebook-page-agent), extract the file, and open PowerShell in the extracted folder.

Run all the commands in steps 2 to 7 from this folder, in the same PowerShell window.

### 2. Connect your Facebook Page

The agent needs your **Page ID** and a **Page access token**, which works like a password for posting to your Page. Meta changes its website often, so some labels may differ.

1. [Create a Meta app](https://developers.facebook.com/apps/creation/). When asked for a use case, choose the one for managing a Page, such as **Manage everything on your Page**.
2. In the app's dashboard, open **App settings > Basic**. You need the **App ID** and **App secret** shown there in a moment.
3. Open the [Graph API Explorer](https://developers.facebook.com/tools/explorer) and select your app under **Meta App**.
4. Add the permissions `pages_show_list`, `pages_read_engagement`, `pages_read_user_content`, and `pages_manage_posts`. The agent uses `pages_read_user_content` only to count comments, so you can leave it out. If you will post videos and `publish_video` is listed, add it too.
5. Generate a **User** access token, and select your Page when Facebook asks which Pages to allow. Copy the token.
6. That token expires quickly, so exchange it for a lasting one. Run this and paste each value when asked:

   ```powershell
   $graph = "https://graph.facebook.com/v24.0"
   $exchange = @{
       grant_type        = "fb_exchange_token"
       client_id         = Read-Host "App ID"
       client_secret     = Read-Host "App secret"
       fb_exchange_token = Read-Host "User token"
   }
   $userToken = (Invoke-RestMethod "$graph/oauth/access_token" -Body $exchange).access_token
   $pages = (Invoke-RestMethod "$graph/me/accounts" -Body @{ access_token = $userToken }).data
   $pages | Format-Table name, id
   ```

7. The table lists your Pages. Note the ID of the one you want, then save its token:

   ```powershell
   $pageId = Read-Host "Page ID"
   $page = $pages | Where-Object id -eq $pageId
   dotnet user-secrets set "Facebook:PageAccessToken" $page.access_token --project FbPageAgent | Out-Null
   ```

8. If the app dashboard shows that the app is in **Development** mode, switch it to **Live** or publish it. **Posts made in Development mode are visible only to people with a role on the app.** Meta may ask for a privacy policy address first. [PRIVACY.md](PRIVACY.md) is the policy for this project's own Page, so use it only as a starting point for yours.

According to [Meta's documentation](https://developers.facebook.com/docs/graph-api/overview/access-levels/), an app used only by people who have a role on it does not need App Review.

### 3. Get the AI keys

| Job | Service | How to get the key |
| --- | --- | --- |
| Text | Google Gemini | Open [Google AI Studio](https://aistudio.google.com/apikey) and choose **Create API key**. |
| Images | Cloudflare Workers AI | Open [Workers AI](https://dash.cloudflare.com/?to=/:account/ai/workers-ai), choose **Use REST API**, and then **Create a Workers AI API Token**. Copy the **Account ID** from the same page for step 4. |

Save both keys:

```powershell
dotnet user-secrets set "Ai:TextApiKey" (Read-Host "Gemini key") --project FbPageAgent | Out-Null
dotnet user-secrets set "Ai:ImageApiKey" (Read-Host "Cloudflare token") --project FbPageAgent | Out-Null
```

These commands use [User Secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets), which stores the keys in your Windows profile, outside the project folder. Never put keys in `appsettings.json` or commit them to Git.

On Gemini's free tier, Google may use what you send to improve its products. That includes your instructions, the topics of earlier posts, and any of your own photos chosen for a post. Set `SendImagesToAi` to `false` to stop sending photos.

### 4. Change the settings

Open the settings file:

```powershell
notepad FbPageAgent\appsettings.json
```

The file contains the values of this project's own Page. **Replace the first two with yours:**

| Setting | Value |
| --- | --- |
| `FacebookPageId` | Your Page ID from step 2 |
| `CloudflareAccountId` | Your Account ID from step 3 |
| `DailyPostTime` | When to publish, in 24-hour time, such as `09:00` |
| `TimeZoneId` | Leave empty to use the computer's time zone, or enter a name listed by `tzutil /l`, such as `Nepal Standard Time` |
| `RequireApproval` | Set this to `true` for now, so that nothing is published until you have seen it |

All the other settings can stay as they are. They are explained under [Settings](#settings).

### 5. Choose what to post about

Open these files, and describe your Page in your own words:

```powershell
notepad FbPageAgent\Prompts\topics.txt
notepad FbPageAgent\Prompts\weekday-themes.txt
notepad FbPageAgent\Prompts\write-post.txt
```

- `topics.txt` says what the posts are about in general.
- `weekday-themes.txt` gives each weekday a theme, one per line, such as `Monday: Programming tips`. Several lines for the same weekday take turns from week to week. A weekday without a line has no theme. Write the weekdays in English.
- `write-post.txt` sets the tone, length, and language.

### 6. Try it without publishing

```powershell
dotnet run --project FbPageAgent -- --dry-run
```

This writes a sample post, creates an image, and shows where the image is saved. Nothing is sent to Facebook. If you don't like the result, change the files from step 5 and run it again.

Always include `-- --dry-run` here. Without it, `dotnet run` starts the real agent.

### 7. Install it as a Windows service

A service runs in the background and starts with Windows, even when nobody is signed in.

> **Note:** If today's posting time has already passed, the agent starts on today's post as soon as it is installed. With `RequireApproval` set to `false`, it also publishes it right away.

Right-click PowerShell, choose **Run as administrator**, and go to the project folder. Choose an install folder outside the project, without spaces in its path:

```powershell
$dir = "C:\FbPageAgentService"
dotnet publish FbPageAgent -c Release -o $dir
powershell -ExecutionPolicy Bypass -File .\install-service.ps1 -InstallDir $dir
```

The last line should say `Service status: Running`. The script copies your keys to the service, which runs under its own limited account.

The script reads the keys from the Windows account that runs it. If you had to sign in as a different administrator, add `-SecretsFile` with the path of your own file: `C:\Users\<you>\AppData\Roaming\Microsoft\UserSecrets\dotnet-FbPageAgent-32ad8b29-953b-45b3-9c0b-f42c8fcfa87c\secrets.json`.

### 8. Publish your first post

The draft is written two hours before the posting time, or within a few minutes if that time has passed. When it is ready, review it in the administrator window:

```powershell
cd C:\FbPageAgentService
.\FbPageAgent.exe --review
```

Press `A` and Enter to approve it. It is published at the posting time, or within about 30 seconds if that has passed. Check the post on your Page, and ask someone who has no role on your Meta app to check that they can see it too.

To publish without approval from now on, set `RequireApproval` to `false` in both `C:\FbPageAgentService\appsettings.json` and the project's `FbPageAgent\appsettings.json`.

## Optional features

Set these up from the project folder. If the service is already installed, [update it](#change-settings-or-update) afterwards.

### Email

The agent can email you every finished draft and every published post, with the image attached. It also emails you when something goes wrong, for example when a key stops working.

1. Fill in the `Email` section of `FbPageAgent\appsettings.json`:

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
   | `SmtpHost`, `SmtpPort` | Your email provider's outgoing mail server. Use port 587 (STARTTLS) or 465 (TLS). |
   | `UserName` | The account that signs in to the mail server. Leave it empty if the server needs no sign-in. |
   | `From`, `FromName` | The sender that receivers see. An empty `From` means `UserName`. |
   | `To` | One or more receivers. They can see each other's addresses. |

2. Get the password. Gmail does not accept your normal one: turn on 2-Step Verification, and then create an [app password](https://myaccount.google.com/apppasswords). Work and school accounts may not offer app passwords.
3. Save the password and send a test:

   ```powershell
   dotnet user-secrets set "Email:Password" (Read-Host "Email password") --project FbPageAgent | Out-Null
   dotnet run --project FbPageAgent -- --test-email
   ```

If you push your copy of the project to a public repository, the addresses in `appsettings.json` become public too.

### Telegram alerts

The agent can message you when a post is published and when something goes wrong.

1. In Telegram, message [@BotFather](https://t.me/BotFather), send `/newbot`, and follow the steps to get a bot token.
2. Open your new bot and send it any message. A bot cannot write to you first.
3. Get your chat ID:

   ```powershell
   $token = Read-Host "Bot token"
   (Invoke-RestMethod "https://api.telegram.org/bot$token/getUpdates").result.message.chat.id
   ```

4. Save both values and send a test:

   ```powershell
   dotnet user-secrets set "Telegram:BotToken" $token --project FbPageAgent | Out-Null
   dotnet user-secrets set "Telegram:ChatId" (Read-Host "Chat ID") --project FbPageAgent | Out-Null
   dotnet run --project FbPageAgent -- --test-alert
   ```

Set `AlertWhenPublished` to `false` to hear only about problems.

### Your own photos and videos

Put `.jpg`, `.jpeg`, `.png`, `.mp4`, or `.mov` files in the `Media` folder inside the install folder. About half of the posts then use one of them, in name order, and the text is written to match. The other posts get an AI image. `MediaProbability` changes the share: `0` never uses your files and `1` always does.

The AI can see photos but not videos. Describe a video in a text file with the same name plus `.txt`, such as `demo.mp4.txt`. This works for photos too.

### Other AI providers

- **Text:** any provider with an OpenAI-compatible chat completions endpoint works. Set `TextEndpoint`, `TextModel`, and `FallbackTextModel`, and save its key as `Ai:TextApiKey`.
- **Images from OpenAI:** set `ImageProvider` to `OpenAi` and `ImageModel` to an OpenAI image model, and save the OpenAI key as `Ai:ImageApiKey`.
- **No AI images:** set `GenerateImages` to `false`. The installer still expects an `Ai:ImageApiKey`, so save any text, such as `none`.

## Everyday use

Run these commands from the install folder, such as `C:\FbPageAgentService`. If access to the `data` folder is denied, use PowerShell as administrator.

### Review a draft

```powershell
.\FbPageAgent.exe --review
```

You can approve the draft, edit the text, ask for a different draft, view or remove the image, ask for a new AI image, or skip the day.

With a posting time of 09:00, the draft is written at 07:00:

- With `RequireApproval` set to `true`, it is published only if you approve it. A draft that is not approved by midnight is dropped.
- With `RequireApproval` set to `false`, it is published at 09:00 unless you change or skip it first.

### See earlier posts

```powershell
.\FbPageAgent.exe --history
```

This lists each post with its topic, a link, and its reactions, comments, and shares. The numbers are updated once a day.

### Change settings or update

**Settings and AI instructions:** edit `appsettings.json` or the files in `Prompts` in the install folder. Changes apply within about 30 seconds, without a restart, except `DataDirectory`. Make the same change in the project's `FbPageAgent` folder, because an update can replace the installed files.

**Keys, passwords, or a new version:** save any new key with `dotnet user-secrets set` as during setup. For a new version, run `git pull`. Then, in PowerShell as administrator, from the project folder:

```powershell
$dir = "C:\FbPageAgentService"
Stop-Service FbPageAgent
dotnet publish FbPageAgent -c Release -o $dir
powershell -ExecutionPolicy Bypass -File .\install-service.ps1 -InstallDir $dir
```

Use the folder you installed to. If you don't remember it, `sc.exe qc FbPageAgent` shows it. Your post history in the `data` folder is kept.

### Stop or remove the service

In PowerShell as administrator:

```powershell
Stop-Service FbPageAgent        # stops it until Windows restarts
sc.exe delete FbPageAgent       # removes the service, but not its files
```

## Troubleshooting

The service writes its log to Windows Event Viewer. To see the latest entries:

```powershell
Get-EventLog -LogName Application -Source FbPageAgent -Newest 10 | Format-List TimeGenerated, Message
```

| Problem | What to do |
| --- | --- |
| Only you can see the posts | Your Meta app is in Development mode. Switch it to Live, as in [step 2](#2-connect-your-facebook-page). |
| Your Page is not in the table in step 2 | Generate the user token again, and select the Page when Facebook asks which Pages to allow. |
| Facebook refuses the post because of the token or permissions | The Page token was cancelled, for example by a password change, or lacks a permission. Repeat step 2, then [update the service](#change-settings-or-update). |
| The installer says a key is missing from User Secrets | Save that key as in steps 2 and 3. If it is already saved, you are probably using a different administrator account; see [step 7](#7-install-it-as-a-windows-service). |
| "The post may or may not be on the Page" | The connection failed before Facebook answered. Check the Page. If the post is missing, run `--review` to send it again. |
| The agent gave up for today | Fix the cause shown in the log, then run `--review` to try again. |
| Drafts are too similar to earlier posts | Add more topics to `topics.txt` and `weekday-themes.txt`. |
| `--history` says that not all reactions and comments could be read | The Page token probably lacks `pages_read_engagement` or `pages_read_user_content`. Repeat [step 2](#2-connect-your-facebook-page) with both, then [update the service](#change-settings-or-update). |
| "agent-state.json is damaged" | [Restore a backup](#backups). |
| The post has no image | Creating the image failed four times, so the post went out as text only. The log shows why. |
| You get no messages at all | The computer may be off or the service stopped, because then nothing can be sent. Check with `Get-Service FbPageAgent`. |

## Reference

### Settings

These are in the `Agent` section of `appsettings.json`. The settings from [step 4](#4-change-the-settings) are not repeated here.

| Setting | Default | Meaning |
| --- | --- | --- |
| `DraftLeadMinutes` | `120` | How long before `DailyPostTime` the draft is written, so there is time for retries and review. Never earlier than midnight. |
| `MaxAttempts` | `10` | Attempts allowed for writing the draft, and again for publishing it. With the default delays, they are spread over about six hours. Images get at most 4. |
| `RetryDelayMinutes` | `5` | Delay before the first retry. It doubles after each further failure, up to 60 minutes. |
| `AlertWhenPublished` | `true` | Send a Telegram message for each published post. Problems are always sent. This does not affect email. |
| `HistorySize` | `365` | Number of recent posts that a new draft must differ from. `0` turns this off. |
| `LearnFromEngagement` | `true` | Read the reactions, comments, and shares of your posts, and favor topics that did well. |
| `ImageRetentionDays` | `30` | Days to keep generated images. `0` keeps them forever. |
| `MediaDirectory` | `Media` | Folder with your own photos and videos. |
| `MediaProbability` | `0.5` | How often a post uses a file from that folder, from `0` (never) to `1` (always). |
| `SendImagesToAi` | `true` | Send the selected photo to the AI provider, so that the text matches it. |
| `GenerateImages` | `true` | Create an AI image for each post that has no file from the `Media` folder. |
| `TextEndpoint`, `TextModel` | Gemini | The service and model that write the text. |
| `FallbackTextModel` | `gemini-3.5-flash-lite` | Used when `TextModel` is overloaded, out of quota, or too slow. Empty turns this off. |
| `TextTimeoutSeconds` | `60` | How long `TextModel` may take before the fallback is used. |
| `ImageProvider` | `Cloudflare` | `Cloudflare` or `OpenAi`. |
| `ImageModel` | `@cf/black-forest-labs/flux-1-schnell` | Model that creates the images. |
| `ImageSize`, `ImageQuality` | `1536x1024`, `medium` | Used by OpenAI only. |
| `DataDirectory` | `data` | Folder for the post history and the generated images. |
| `PromptsDirectory` | `Prompts` | Folder with the AI instructions. |
| `FacebookGraphApiVersion` | `v24.0` | Version of Facebook's API. Meta retires old versions, so this needs an update from time to time. |

### AI instructions

These are plain text files in the `Prompts` folder:

| File | Purpose |
| --- | --- |
| `topics.txt` | What the page posts about |
| `weekday-themes.txt` | A theme for each weekday |
| `write-post.txt` | Tone, length, language, and rules for the post text |
| `match-media.txt` | How the text should relate to a file from the `Media` folder |
| `create-image.txt` | Tells the text AI how to describe the image that will be generated |
| `check-repeats.txt` | What counts as repeating an earlier post |

### How repeats are avoided

The agent records every post it publishes, and a second AI request compares each new draft with that record. A draft that repeats an earlier post is rewritten, up to three times. The third try ignores the weekday theme. If all three are repeats, the agent tries again without the selected photo or video, or later if there was none.

- Only posts published by the agent are recorded, not posts you add to the Page yourself.
- A draft that you edit during review is not checked again.
- The record is in `data\agent-state.json`. Keep the `data` folder if you move the agent to another computer.

### Learning from reactions

Once a day, before writing the draft, the agent reads the totals for its posts from the last 30 days. It then tells the AI which topics did better than average, so that it picks something similar but new.

- This starts when 10 posts have been measured, not counting the last two days. Posts published before this feature was added cannot be measured.
- Comments and shares count twice as much as reactions.
- With few followers, the numbers depend mostly on chance, so don't expect much from it at first.
- Posts about your own photos and videos are not affected by this or by the weekday themes.
- Only totals are read, not who reacted or what they wrote.

### Backups

After each post, the agent copies its record to `data\backups` and keeps the last 30 copies. They are on the same disk, so copy that folder somewhere else now and then.

To restore the newest copy, run this in PowerShell as administrator, from the install folder:

```powershell
Stop-Service FbPageAgent
$backup = Get-ChildItem data\backups\agent-state-*.json | Sort-Object Name | Select-Object -Last 1
Copy-Item $backup.FullName data\agent-state.json
Start-Service FbPageAgent
```

## Good to know

- AI-generated posts can be wrong. With `RequireApproval` set to `false`, nobody checks a post before it is public.
- The AI also decides whether two posts are too similar, so it can miss a repeat.
- The agent publishes at most one post a day. Failed attempts are retried until midnight at the latest.
- If it is unclear whether a post was published, the agent does not retry, to avoid posting twice.
- Generated images are kept in `data\images` and deleted after 30 days.
