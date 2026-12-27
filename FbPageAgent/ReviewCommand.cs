using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>The interactive --review command: approve, change, skip, or retry today's post.</summary>
public sealed class ReviewCommand(
    PostStateStore stateStore,
    PostSchedule schedule,
    IOptions<AgentOptions> options)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var draft = (await stateStore.ReadAsync(cancellationToken)).Current;
            if (draft is null || draft.Date != DateOnly.FromDateTime(schedule.LocalNow))
            {
                Console.WriteLine(
                    $"There is no draft for today yet. The service writes it at {schedule.DraftTime:HH\\:mm}.");
                return;
            }

            Print(draft);
            if (draft.NextAttemptUtc is { } nextAttempt && nextAttempt > schedule.UtcNow)
            {
                await OfferEarlyRetryAsync(draft, nextAttempt, cancellationToken);
                return;
            }

            if (draft.Status == DraftStatus.PendingReview && !options.Value.RequireApproval)
            {
                Console.WriteLine(
                    $"Approval is not required. This draft is published at {schedule.PostTime:HH\\:mm} " +
                    "unless you change or skip it.");
            }

            if (draft.Status is DraftStatus.Drafting or DraftStatus.Illustrating)
            {
                Console.WriteLine("The service is still preparing this draft. Run --review again in a minute.");
            }

            var finished = draft.Status switch
            {
                DraftStatus.PendingReview => await ReviewAsync(draft, cancellationToken),
                DraftStatus.Failed => await OfferRetryAsync(draft, cancellationToken),
                _ => true
            };
            if (finished)
            {
                return;
            }
        }
    }

    private static void Print(PostDraft draft)
    {
        Console.WriteLine();
        Console.WriteLine($"Date:   {draft.Date:yyyy-MM-dd}");
        Console.WriteLine($"Status: {draft.Status}");
        Console.WriteLine(
            $"Media:  {draft.MediaPath ?? "none (text only)"}{(draft.MediaIsGenerated ? " (AI image)" : "")}");
        if (draft.Topic is not null)
        {
            Console.WriteLine($"Topic:  {draft.Topic}");
        }

        if (draft.LastError is not null)
        {
            Console.WriteLine($"Error:  {draft.LastError}");
        }

        if (draft.Text is not null)
        {
            Console.WriteLine($"{Environment.NewLine}{draft.Text}");
        }

        Console.WriteLine();
    }

    private async Task<bool> ReviewAsync(PostDraft draft, CancellationToken cancellationToken)
    {
        var hasMedia = draft.MediaPath is not null;
        var canCreateImage = options.Value.GenerateImages;
        var menu = "[A]pprove, [E]dit text, [R]eplace with a new draft, " +
                   (hasMedia ? "[V]iew media, [T]ext only, " : "") +
                   (canCreateImage ? "[N]ew AI image, " : "") +
                   "[S]kip today, [Q]uit: ";
        switch (Ask(menu))
        {
            case "v" when hasMedia:
                OpenMedia(draft.MediaPath!);
                return false;

            case "t" when hasMedia:
                await ChangeAsync(draft, RemoveMedia, "The media was removed.", cancellationToken);
                return false;

            case "n" when canCreateImage:
                await ChangeAsync(
                    draft,
                    current =>
                    {
                        RemoveMedia(current);
                        current.Status = DraftStatus.Illustrating;
                    },
                    "The service will create a new image shortly. Run --review again in a minute or two.",
                    cancellationToken);
                return true;

            case "a":
                await ChangeAsync(
                    draft,
                    current => current.Status = DraftStatus.Approved,
                    TimeOnly.FromDateTime(schedule.LocalNow) < schedule.PostTime
                        ? $"Approved. The service will publish it at {schedule.PostTime:HH\\:mm}."
                        : "Approved. The service will publish it within about 30 seconds.",
                    cancellationToken);
                return true;

            case "e":
                var edited = EditText(draft.Text!);
                if (edited.Length == 0 || edited == draft.Text)
                {
                    Console.WriteLine("The draft was not changed.");
                    return false;
                }

                await ChangeAsync(
                    draft,
                    current =>
                    {
                        current.Text = edited;
                        current.Topic = null;
                    },
                    "Saved. Check that any media still fits the text, then approve the draft.",
                    cancellationToken);
                return false;

            case "r":
                await ChangeAsync(
                    draft,
                    current =>
                    {
                        current.RejectedTexts.Add(current.Text!);
                        current.Text = null;
                        current.Topic = null;
                        current.Status = DraftStatus.Drafting;
                        if (current.MediaIsGenerated)
                        {
                            // That image illustrated the old text. Files from the media folder are kept.
                            RemoveMedia(current);
                        }
                    },
                    "The service will write a new draft shortly. Run --review again in a minute.",
                    cancellationToken);
                return true;

            case "s":
                await ChangeAsync(
                    draft,
                    current => current.Status = DraftStatus.Skipped,
                    "Nothing will be published today.",
                    cancellationToken);
                return true;

            case "q" or null:
                return true;

            default:
                return false;
        }
    }

    private async Task OfferEarlyRetryAsync(
        PostDraft draft,
        DateTimeOffset nextAttempt,
        CancellationToken cancellationToken)
    {
        var localTime = TimeZoneInfo.ConvertTime(nextAttempt, schedule.TimeZone);
        Console.WriteLine($"The last attempt failed. The service tries again at {localTime:HH\\:mm}.");
        if (Ask("Try now instead? [y/N]: ") == "y")
        {
            await ChangeAsync(
                draft,
                current => current.NextAttemptUtc = null,
                "The service will try again within about 30 seconds.",
                cancellationToken);
        }
    }

    private async Task<bool> OfferRetryAsync(PostDraft draft, CancellationToken cancellationToken)
    {
        if (draft.MayBePublished)
        {
            Console.WriteLine("This post may already be on the Page. Check before you try again.");
        }

        if (Ask("Try again? [y/N]: ") == "y")
        {
            await ChangeAsync(
                draft,
                current =>
                {
                    current.Status = current.Text is null ? DraftStatus.Drafting : DraftStatus.Approved;
                    current.Attempts = 0;
                    current.NextAttemptUtc = null;
                    current.LastError = null;
                    current.MayBePublished = false;
                },
                "The service will try again within about 30 seconds.",
                cancellationToken);
        }

        return true;
    }

    /// <summary>Applies the change only if the draft is still the one that was shown.</summary>
    private async Task ChangeAsync(
        PostDraft shown,
        Action<PostDraft> change,
        string confirmation,
        CancellationToken cancellationToken)
    {
        var changed = await stateStore.UpdateAsync(state =>
        {
            if (state.Current is not { } current ||
                current.Date != shown.Date ||
                current.Status != shown.Status ||
                current.Text != shown.Text ||
                current.MediaPath != shown.MediaPath)
            {
                return false;
            }

            change(current);
            return true;
        }, cancellationToken);

        Console.WriteLine(changed
            ? confirmation
            : "The draft changed while you were reviewing it, so nothing was saved. Run --review again.");
    }

    private static void RemoveMedia(PostDraft draft)
    {
        draft.MediaPath = null;
        draft.MediaIsGenerated = false;
    }

    private static void OpenMedia(string path)
    {
        if (!File.Exists(path))
        {
            Console.WriteLine("The file no longer exists.");
            return;
        }

        using var viewer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static string? Ask(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine()?.Trim().ToLowerInvariant();
    }

    private static string EditText(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"FbPageAgent-draft-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(path, text.ReplaceLineEndings());
            using var editor = Process.Start("notepad.exe", [path]);
            Console.Write("Save the file in Notepad, then press Enter here to continue: ");
            Console.ReadLine();
            return File.ReadAllText(path).ReplaceLineEndings("\n").Trim();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
