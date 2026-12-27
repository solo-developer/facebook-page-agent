# Facebook Page Agent

A .NET 10 worker that writes one practical technology post each day, waits for your approval, and publishes it to a Facebook Page. It runs as a Windows service or as a console app. Images and videos are optional and are uploaded directly to Meta; the media files do not need public URLs.

## Configure

1. Create a Meta app and obtain a **Page access token** with the permissions required to publish to your Page, including `pages_manage_posts`. Keep the token private.
2. Set `Agent:FacebookPageId` in `FbPageAgent\appsettings.json` before publishing, or in `appsettings.json` beside the published executable.
3. Set the secrets in an elevated PowerShell window. Machine-level environment variables are read by the service at startup:

   ```powershell
   [Environment]::SetEnvironmentVariable("Facebook__PageAccessToken", "YOUR_PAGE_ACCESS_TOKEN", "Machine")
   [Environment]::SetEnvironmentVariable("OpenAI__ApiKey", "YOUR_OPENAI_API_KEY", "Machine")
   ```

   Restrict access to the computer and service account; do not put tokens in `appsettings.json` or commit them.
4. Adjust `Agent:DailyPostTime` (24-hour `HH:mm`), `Agent:TimeZoneId` (empty means the computer's local time zone), `Agent:TopicGuidance`, and `Agent:MediaProbability` in `FbPageAgent\appsettings.json`. The other settings are listed under [Settings](#settings).
5. Optionally add `.jpg`, `.jpeg`, `.png`, `.mp4`, or `.mov` files to a `Media` folder beside the published executable (create the folder if needed). Alternatively, set `Agent:MediaDirectory` to an absolute path. When media is selected, the service rotates through the files in name order.

   The post is written to match the selected file. Images are sent to the AI provider so it can see them. Videos are not, so describe each one in a text file named after it, for example `demo.mp4.txt`. Descriptions also work for images.

The service uses an OpenAI-compatible chat completions endpoint. Set `Agent:OpenAiEndpoint` and `Agent:OpenAiModel` to use another compatible provider. If its model does not accept images, set `Agent:SendImagesToAi` to `false`.

### Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `RequireApproval` | `true` | Publish only drafts approved with `--review`. When `false`, posts are published without review. |
| `DraftLeadMinutes` | `120` | How long before `DailyPostTime` the draft is written, so there is time to review it. Never earlier than midnight. |
| `MaxAttempts` | `4` | Attempts allowed for writing the draft, and again for publishing it. |
| `RetryDelayMinutes` | `5` | Delay before the first retry. It doubles after each further failure. |
| `HistorySize` | `30` | Number of recent posts the AI is told not to repeat. |
| `SendImagesToAi` | `true` | Send the selected image to the AI provider. |

## Test and publish

From the repository root:

```powershell
dotnet run --project FbPageAgent -- --dry-run
dotnet publish FbPageAgent -c Release -r win-x64 --self-contained true
```

`--dry-run` asks the AI provider for a draft and prints it; it does **not** publish to Facebook or save the draft.

## Review the daily draft

With the default settings, the draft is ready at 07:00 and is published at 09:00 if you have approved it. Run this from the folder that contains the published executable:

```powershell
.\FbPageAgent.exe --review
```

You can approve the draft, edit it in Notepad, ask for a different one, or skip the day. A draft approved after the posting time is published within about 30 seconds. A draft that is not approved by midnight is dropped.

The service must be running, because it does the writing and publishing. If access to the `data` folder is denied, use an elevated PowerShell window.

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
- If the connection fails before Facebook confirms a post, the post may already be on the Page. The agent does not retry in that case, to avoid a duplicate. Check the Page, then run `--review` if the post is missing.
- AI-generated posts can be inaccurate. Check the facts before you approve a draft, especially if you plan to turn off `RequireApproval`.
- The AI is told to avoid recent topics, but this is an instruction, not a guarantee. Use the review step to replace a draft that feels repetitive.
- The Page token must be valid and authorized for the target Page. Meta may require app review or business verification for the permissions and token setup you use.
