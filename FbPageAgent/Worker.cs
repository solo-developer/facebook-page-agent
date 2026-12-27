using Microsoft.Extensions.Options;

namespace FbPageAgent;

public sealed class Worker(
    ILogger<Worker> logger,
    IOptionsMonitor<AgentOptions> options,
    PostSchedule schedule,
    MediaLibrary mediaLibrary,
    PostGenerator postGenerator,
    ImageGenerator imageGenerator,
    FacebookPublisher facebookPublisher,
    EngagementReader engagementReader,
    PostStateStore stateStore,
    TelegramNotifier notifier,
    EmailNotifier emailNotifier) : BackgroundService
{
    private const int MaxImageAttempts = 4;
    private const int AttemptsBeforeAlert = 3;
    private const int MaxRetryDelayMinutes = 60;

    private AgentOptions Settings => options.CurrentValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ValidateSettings();

        logger.LogInformation(
            "Facebook Page agent is running. Drafts at {DraftTime}, posts at {PostTime} ({TimeZone}). " +
            "Approval required: {RequireApproval}. Telegram alerts: {Alerts}. Email: {Email}.",
            schedule.DraftTime,
            schedule.PostTime,
            schedule.TimeZone.Id,
            Settings.RequireApproval,
            notifier.IsConfigured ? "on" : "off",
            emailNotifier.IsEnabled ? "on" : "off");

        string? lastProblem = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                lastProblem = null;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "The agent could not complete this check. Trying again shortly.");

                // This repeats every 30 seconds until it is fixed, so report each problem once.
                if (exception.Message != lastProblem)
                {
                    lastProblem = exception.Message;
                    await ReportProblemAsync(
                        $"The agent is stuck and keeps retrying: {exception.Message}",
                        stoppingToken);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private void ValidateSettings()
    {
        if (Settings.MediaProbability is < 0 or > 1)
        {
            throw new InvalidOperationException(
                "Agent:MediaProbability must be between 0 and 1.");
        }

        if (Settings.MaxAttempts < 1 || Settings.RetryDelayMinutes < 1 || Settings.HistorySize < 0 ||
            Settings.TextTimeoutSeconds < 1 || Settings.ImageRetentionDays < 0)
        {
            throw new InvalidOperationException(
                "Agent:MaxAttempts, Agent:RetryDelayMinutes, and Agent:TextTimeoutSeconds must be at least 1, and " +
                "Agent:HistorySize and Agent:ImageRetentionDays cannot be negative.");
        }
    }

    /// <summary>Moves today's post forward by whichever steps are due now.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        // Settings can change while the agent runs, so check them every time.
        ValidateSettings();
        await CloseInterruptedPublishAsync(cancellationToken);

        var localNow = schedule.LocalNow;
        var today = DateOnly.FromDateTime(localNow);
        var time = TimeOnly.FromDateTime(localNow);

        var state = await stateStore.ReadAsync(cancellationToken);
        if (state.Current?.Date != today)
        {
            if (time < schedule.DraftTime)
            {
                return;
            }

            state = await StartDayAsync(today, cancellationToken);
        }

        if (IsDue(state.Current!, DraftStatus.Drafting))
        {
            await WriteDraftAsync(state, cancellationToken);
            state = await stateStore.ReadAsync(cancellationToken);
        }

        if (IsDue(state.Current!, DraftStatus.Illustrating))
        {
            await IllustrateAsync(state.Current!, cancellationToken);
            state = await stateStore.ReadAsync(cancellationToken);
        }

        if (time < schedule.PostTime)
        {
            return;
        }

        if (!Settings.RequireApproval && state.Current!.Status == DraftStatus.PendingReview)
        {
            // Without required approval, review is optional and ends at the posting time.
            await stateStore.UpdateAsync(current =>
            {
                if (current.Current?.Status != DraftStatus.PendingReview)
                {
                    return false;
                }

                current.Current.Status = DraftStatus.Approved;
                return true;
            }, cancellationToken);
            state = await stateStore.ReadAsync(cancellationToken);
        }

        if (IsDue(state.Current!, DraftStatus.Approved))
        {
            await PublishAsync(today, cancellationToken);
        }
    }

    private bool IsDue(PostDraft draft, DraftStatus status) =>
        draft.Status == status &&
        (draft.NextAttemptUtc is null || draft.NextAttemptUtc <= schedule.UtcNow);

    private async Task<AgentState> StartDayAsync(DateOnly today, CancellationToken cancellationToken)
    {
        PostDraft? dropped = null;
        await stateStore.UpdateAsync(state =>
        {
            if (state.Current is
                {
                    Status: DraftStatus.Drafting or DraftStatus.Illustrating or
                        DraftStatus.PendingReview or DraftStatus.Approved
                } unfinished)
            {
                dropped = unfinished;
            }

            state.Current = new PostDraft
            {
                Date = today,
                Status = DraftStatus.Drafting,
                MediaPath = mediaLibrary.PickNext(state.LastMediaFile)
            };
            return true;
        }, cancellationToken);

        if (dropped is not null)
        {
            logger.LogWarning(
                "The post for {Date} was never published (status: {Status}) and has been dropped.",
                dropped.Date,
                dropped.Status);
            await ReportProblemAsync(
                $"The post for {dropped.Date:yyyy-MM-dd} was never published (status: {dropped.Status}) " +
                $"and has been dropped.{(dropped.LastError is null ? "" : $"\n\nLast error: {dropped.LastError}")}",
                cancellationToken);
        }

        imageGenerator.DeleteOldImages();
        if (Settings.LearnFromEngagement)
        {
            await engagementReader.RefreshAsync(cancellationToken);
        }

        return await stateStore.ReadAsync(cancellationToken);
    }

    private async Task WriteDraftAsync(AgentState state, CancellationToken cancellationToken)
    {
        var draft = state.Current!;
        GeneratedPost post;
        try
        {
            post = await postGenerator.GenerateAsync(
                draft.Date,
                draft.MediaPath,
                [.. state.RecentTopics(Settings.HistorySize), .. draft.RejectedTexts],
                Settings.LearnFromEngagement ? state.PopularTopics(draft.Date) : [],
                cancellationToken);
        }
        catch (DuplicateContentException) when (draft.MediaPath is not null)
        {
            // The file only leads to topics that were already covered, so move on without it.
            await stateStore.UpdateAsync(current =>
            {
                current.LastMediaFile = Path.GetFileName(draft.MediaPath);
                current.Current!.MediaPath = null;
                return true;
            }, cancellationToken);
            logger.LogWarning(
                "Every draft about {Media} repeated an earlier post. Today's post will be written without it.",
                Path.GetFileName(draft.MediaPath));
            return;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            await RecordFailureAsync(DraftStatus.Drafting, "Writing the post", exception, cancellationToken);
            return;
        }

        var needsImage = draft.MediaPath is null && Settings.GenerateImages;
        await UpdateDraftAsync(current =>
        {
            current.Text = post.Text;
            current.Topic = post.Topic;
            current.Status = needsImage ? DraftStatus.Illustrating : DraftStatus.PendingReview;
            current.Attempts = 0;
            current.NextAttemptUtc = null;
            current.LastError = null;
        }, cancellationToken);

        if (!needsImage)
        {
            await AnnounceDraftAsync(cancellationToken);
        }
    }

    private async Task IllustrateAsync(PostDraft draft, CancellationToken cancellationToken)
    {
        string? imagePath = null;
        try
        {
            imagePath = await imageGenerator.CreateAsync(draft.Text!, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (draft.Attempts + 1 < Math.Min(MaxImageAttempts, Settings.MaxAttempts))
            {
                await RecordFailureAsync(
                    DraftStatus.Illustrating,
                    "Creating the image",
                    exception,
                    cancellationToken);
                return;
            }

            // The text is good, so a missing image is no reason to lose the day's post.
            logger.LogWarning(exception, "The image could not be created. Continuing with a text-only post.");
            await ReportProblemAsync(
                $"The image could not be created, so today's post will be text only.\n\nError: {exception.Message}",
                cancellationToken);
        }

        await UpdateDraftAsync(current =>
        {
            current.MediaPath = imagePath;
            current.MediaIsGenerated = imagePath is not null;
            current.Status = DraftStatus.PendingReview;
            current.Attempts = 0;
            current.NextAttemptUtc = null;
            current.LastError = imagePath is null ? current.LastError : null;
        }, cancellationToken);
        await AnnounceDraftAsync(cancellationToken);
    }

    /// <summary>Reports a draft that is finished, including its image.</summary>
    private async Task AnnounceDraftAsync(CancellationToken cancellationToken)
    {
        var draft = (await stateStore.ReadAsync(cancellationToken)).Current!;
        var next = Settings.RequireApproval
            ? "It is waiting for approval. Run FbPageAgent.exe --review."
            : TimeOnly.FromDateTime(schedule.LocalNow) < schedule.PostTime
                ? $"It is published at {schedule.PostTime:HH\\:mm} unless you change it with FbPageAgent.exe --review."
                : "It is published right away.";
        logger.LogInformation("The draft for {Date} is ready. {Next}", draft.Date, next);
        await emailNotifier.NotifyAsync(
            $"Facebook draft ready for {draft.Date:yyyy-MM-dd}",
            $"The draft is ready. {next}\n\n{Describe(draft)}",
            draft.MediaPath,
            cancellationToken);
    }

    private static string Describe(PostDraft draft) =>
        (draft.Topic is null ? "" : $"Topic: {draft.Topic}\n") +
        $"Media: {MediaName(draft)}\n\n{draft.Text}";

    private static string MediaName(PostDraft draft) =>
        draft.MediaPath is null ? "text only" : Path.GetFileName(draft.MediaPath);

    private async Task PublishAsync(DateOnly today, CancellationToken cancellationToken)
    {
        // Saved before the request is sent, so a crash during publishing can never cause a repost.
        PostDraft? draft = null;
        await stateStore.UpdateAsync(state =>
        {
            if (state.Current is not { Status: DraftStatus.Approved } approved || approved.Date != today)
            {
                return false;
            }

            approved.Status = DraftStatus.Publishing;
            draft = approved;
            return true;
        }, cancellationToken);

        if (draft is null)
        {
            return;
        }

        string postId;
        try
        {
            postId = await facebookPublisher.PublishAsync(draft.Text!, draft.MediaPath, cancellationToken);
        }
        catch (PublishOutcomeUnknownException exception)
        {
            await MarkOutcomeUnknownAsync(exception.Message, exception, cancellationToken);
            return;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            await RecordFailureAsync(DraftStatus.Approved, "Publishing", exception, cancellationToken);
            return;
        }

        // The post is live, so record it even if the service is being stopped right now.
        await stateStore.UpdateAsync(state =>
        {
            state.Current!.Status = DraftStatus.Published;
            state.Current.LastError = null;
            Remember(state, postId);
            return true;
        }, CancellationToken.None);
        await BackUpStateAsync(today);

        var media = MediaName(draft);
        logger.LogInformation("Published today's Facebook Page post ({Media}).", media);
        if (Settings.AlertWhenPublished)
        {
            await notifier.AlertAsync(
                $"Published today's Facebook post ({media}):\n\n{draft.Text}",
                cancellationToken);
        }

        await emailNotifier.NotifyAsync(
            $"Facebook post published for {draft.Date:yyyy-MM-dd}",
            $"The post is now on the Page.\n\n{Describe(draft)}",
            draft.MediaPath,
            cancellationToken);
    }

    private async Task RecordFailureAsync(
        DraftStatus retryStatus,
        string step,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var attempts = 0;
        var delay = TimeSpan.Zero;
        await UpdateDraftAsync(draft =>
        {
            attempts = ++draft.Attempts;
            draft.LastError = exception.Message;
            if (attempts >= Settings.MaxAttempts)
            {
                draft.Status = DraftStatus.Failed;
                draft.NextAttemptUtc = null;
                return;
            }

            delay = TimeSpan.FromMinutes(Math.Min(
                Settings.RetryDelayMinutes * Math.Pow(2, attempts - 1),
                Math.Max(Settings.RetryDelayMinutes, MaxRetryDelayMinutes)));
            draft.Status = retryStatus;
            draft.NextAttemptUtc = schedule.UtcNow + delay;
        }, cancellationToken);

        if (attempts >= Settings.MaxAttempts)
        {
            logger.LogError(
                exception,
                "{Step} failed {Attempts} times, so the agent gave up for today. After fixing the " +
                "cause, run FbPageAgent.exe --review to try again.",
                step,
                attempts);
            await ReportProblemAsync(
                $"{step} failed {attempts} times, so there is no post today. After fixing the cause, run " +
                $"FbPageAgent.exe --review to try again.\n\nError: {exception.Message}",
                cancellationToken);
        }
        else
        {
            logger.LogWarning(
                exception,
                "{Step} failed (attempt {Attempt} of {MaxAttempts}). Next attempt in {Minutes} minutes.",
                step,
                attempts,
                Settings.MaxAttempts,
                delay.TotalMinutes);

            // Retries go on for hours, so report a lasting problem early. Images have their own alert.
            if (attempts == AttemptsBeforeAlert && retryStatus != DraftStatus.Illustrating)
            {
                await ReportProblemAsync(
                    $"{step} has failed {attempts} times. The agent keeps trying; the next attempt is in " +
                    $"{delay.TotalMinutes:0} minutes.\n\nError: {exception.Message}",
                    cancellationToken);
            }
        }
    }

    /// <summary>A post still marked as publishing means the agent stopped before it got an answer.</summary>
    private async Task CloseInterruptedPublishAsync(CancellationToken cancellationToken)
    {
        var state = await stateStore.ReadAsync(cancellationToken);
        if (state.Current?.Status == DraftStatus.Publishing)
        {
            await MarkOutcomeUnknownAsync(
                "The agent stopped while the post was being published.",
                null,
                cancellationToken);
        }
    }

    private async Task MarkOutcomeUnknownAsync(
        string reason,
        Exception? exception,
        CancellationToken cancellationToken)
    {
        var date = default(DateOnly);
        await stateStore.UpdateAsync(state =>
        {
            state.Current!.Status = DraftStatus.Failed;
            state.Current.MayBePublished = true;
            state.Current.LastError = reason;
            Remember(state, null);
            date = state.Current.Date;
            return true;
        }, cancellationToken);
        await BackUpStateAsync(date);

        logger.LogError(
            exception,
            "The post may or may not be on the Page: {Reason} It will not be retried automatically, " +
            "to avoid a duplicate. Check the Page, then run FbPageAgent.exe --review if it is missing.",
            reason);
        await ReportProblemAsync(
            "Today's post may or may not be on the Page, so it will not be retried automatically. Check the " +
            $"Page, then run FbPageAgent.exe --review if it is missing.\n\nReason: {reason}",
            cancellationToken);
    }

    /// <summary>Runs after every change to the post history. A failed backup must not stop the agent.</summary>
    private async Task BackUpStateAsync(DateOnly date)
    {
        try
        {
            await stateStore.BackUpAsync(date, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The post history could not be backed up.");
        }
    }

    private static void Remember(AgentState state, string? postId)
    {
        var draft = state.Current!;
        state.History.RemoveAll(post => post.Date == draft.Date);
        var mediaFile = Path.GetFileName(draft.MediaPath);
        state.History.Add(new PublishedPost(draft.Date, draft.Text!, draft.Topic, mediaFile, postId));
        if (!draft.MediaIsGenerated)
        {
            state.LastMediaFile = mediaFile ?? state.LastMediaFile;
        }
    }

    /// <summary>Tells the owner about a problem through every channel that is turned on.</summary>
    private async Task ReportProblemAsync(string text, CancellationToken cancellationToken)
    {
        await notifier.AlertAsync(text, cancellationToken);
        await emailNotifier.NotifyAsync(
            $"Facebook Page agent problem on {schedule.LocalNow:yyyy-MM-dd}",
            text,
            null,
            cancellationToken);
    }

    private Task UpdateDraftAsync(Action<PostDraft> change, CancellationToken cancellationToken) =>
        stateStore.UpdateAsync(state =>
        {
            change(state.Current!);
            return true;
        }, cancellationToken);
}
