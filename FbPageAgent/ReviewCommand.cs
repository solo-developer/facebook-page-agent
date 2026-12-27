using System.Diagnostics;

namespace FbPageAgent;

/// <summary>The interactive --review command: approve, edit, replace, skip, or retry today's post.</summary>
public sealed class ReviewCommand(PostStateStore stateStore, PostSchedule schedule)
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
        Console.WriteLine($"Media:  {draft.MediaPath ?? "none (text only)"}");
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
        switch (Ask("[A]pprove, [E]dit, [R]eplace with a new draft, [S]kip today, [Q]uit: "))
        {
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
                    "Saved. The edited draft still needs your approval.",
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
                current.Text != shown.Text)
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
