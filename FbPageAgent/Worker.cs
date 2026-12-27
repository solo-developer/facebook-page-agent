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
    PostStateStore stateStore) : BackgroundService
{
    private AgentOptions Settings => options.CurrentValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ValidateSettings();

        logger.LogInformation(
            "Facebook Page agent is running. Drafts at {DraftTime}, posts at {PostTime} ({TimeZone}). " +
            "Approval required: {RequireApproval}.",
            schedule.DraftTime,
            schedule.PostTime,
            schedule.TimeZone.Id,
            Settings.RequireApproval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "The agent could not complete this check. Trying again shortly.");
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
            Settings.TextTimeoutSeconds < 1)
        {
            throw new InvalidOperationException(
                "Agent:MaxAttempts, Agent:RetryDelayMinutes, and Agent:TextTimeoutSeconds must be at least 1, and " +
                "Agent:HistorySize cannot be negative.");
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

        if (!Settings.RequireApproval && state.Current!.Status == DraftStatus.PendingReview)
        {
            // Review was turned off while this draft was waiting for it.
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

        if (time >= schedule.PostTime && IsDue(state.Current!, DraftStatus.Approved))
        {
            await PublishAsync(today, cancellationToken);
        }
    }

    private bool IsDue(PostDraft draft, DraftStatus status) =>
        draft.Status == status &&
        (draft.NextAttemptUtc is null || draft.NextAttemptUtc <= schedule.UtcNow);

    private async Task<AgentState> StartDayAsync(DateOnly today, CancellationToken cancellationToken)
    {
        await stateStore.UpdateAsync(state =>
        {
            if (state.Current is
                {
                    Status: DraftStatus.Drafting or DraftStatus.Illustrating or
                        DraftStatus.PendingReview or DraftStatus.Approved
                } unfinished)
            {
                logger.LogWarning(
                    "The post for {Date} was never published (status: {Status}) and has been dropped.",
                    unfinished.Date,
                    unfinished.Status);
            }

            state.Current = new PostDraft
            {
                Date = today,
                Status = DraftStatus.Drafting,
                MediaPath = mediaLibrary.PickNext(state.LastMediaFile)
            };
            return true;
        }, cancellationToken);

        return await stateStore.ReadAsync(cancellationToken);
    }

    private async Task WriteDraftAsync(AgentState state, CancellationToken cancellationToken)
    {
        var draft = state.Current!;
        GeneratedPost post;
        try
        {
            post = await postGenerator.GenerateAsync(
                draft.MediaPath,
                [.. state.RecentTopics(Settings.HistorySize), .. draft.RejectedTexts],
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
            current.Status = needsImage ? DraftStatus.Illustrating : ReadyStatus;
            current.Attempts = 0;
            current.NextAttemptUtc = null;
            current.LastError = null;
        }, cancellationToken);

        if (!needsImage)
        {
            LogReady(draft);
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
            if (draft.Attempts + 1 < Settings.MaxAttempts)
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
        }

        await UpdateDraftAsync(current =>
        {
            current.MediaPath = imagePath;
            current.MediaIsGenerated = imagePath is not null;
            current.Status = ReadyStatus;
            current.Attempts = 0;
            current.NextAttemptUtc = null;
            current.LastError = imagePath is null ? current.LastError : null;
        }, cancellationToken);
        LogReady(draft);
    }

    private DraftStatus ReadyStatus =>
        Settings.RequireApproval ? DraftStatus.PendingReview : DraftStatus.Approved;

    private void LogReady(PostDraft draft)
    {
        if (Settings.RequireApproval)
        {
            logger.LogInformation(
                "The draft for {Date} is waiting for approval. Run FbPageAgent.exe --review.",
                draft.Date);
        }
    }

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

        try
        {
            await facebookPublisher.PublishAsync(draft.Text!, draft.MediaPath, cancellationToken);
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
            Remember(state);
            return true;
        }, CancellationToken.None);

        logger.LogInformation(
            "Published today's Facebook Page post ({Media}).",
            draft.MediaPath is null ? "text only" : Path.GetFileName(draft.MediaPath));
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

            delay = TimeSpan.FromMinutes(Settings.RetryDelayMinutes * Math.Pow(2, attempts - 1));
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
        await stateStore.UpdateAsync(state =>
        {
            state.Current!.Status = DraftStatus.Failed;
            state.Current.MayBePublished = true;
            state.Current.LastError = reason;
            Remember(state);
            return true;
        }, cancellationToken);

        logger.LogError(
            exception,
            "The post may or may not be on the Page: {Reason} It will not be retried automatically, " +
            "to avoid a duplicate. Check the Page, then run FbPageAgent.exe --review if it is missing.",
            reason);
    }

    private static void Remember(AgentState state)
    {
        var draft = state.Current!;
        state.History.RemoveAll(post => post.Date == draft.Date);
        var mediaFile = Path.GetFileName(draft.MediaPath);
        state.History.Add(new PublishedPost(draft.Date, draft.Text!, draft.Topic, mediaFile));
        if (!draft.MediaIsGenerated)
        {
            state.LastMediaFile = mediaFile ?? state.LastMediaFile;
        }
    }

    private Task UpdateDraftAsync(Action<PostDraft> change, CancellationToken cancellationToken) =>
        stateStore.UpdateAsync(state =>
        {
            change(state.Current!);
            return true;
        }, cancellationToken);
}
