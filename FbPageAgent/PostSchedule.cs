using System.Globalization;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>Validates the schedule settings and answers "what day is it, and is it time yet?".</summary>
public sealed class PostSchedule
{
    private readonly TimeProvider _timeProvider;

    public PostSchedule(IOptions<AgentOptions> options, TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        var settings = options.Value;

        if (!TimeOnly.TryParse(
                settings.DailyPostTime,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var postTime))
        {
            throw new InvalidOperationException(
                $"Agent:DailyPostTime must be a valid time such as 09:00; received '{settings.DailyPostTime}'.");
        }

        if (settings.DraftLeadMinutes < 0)
        {
            throw new InvalidOperationException("Agent:DraftLeadMinutes cannot be negative.");
        }

        PostTime = postTime;

        // Drafts belong to one calendar day, so the lead time never reaches back past midnight.
        var lead = settings.RequireApproval ? TimeSpan.FromMinutes(settings.DraftLeadMinutes) : TimeSpan.Zero;
        DraftTime = lead >= postTime.ToTimeSpan() ? TimeOnly.MinValue : postTime.Add(-lead);

        TimeZone = string.IsNullOrWhiteSpace(settings.TimeZoneId)
            ? TimeZoneInfo.Local
            : TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId);
    }

    public TimeOnly PostTime { get; }
    public TimeOnly DraftTime { get; }
    public TimeZoneInfo TimeZone { get; }
    public DateTimeOffset UtcNow => _timeProvider.GetUtcNow();
    public DateTime LocalNow => TimeZoneInfo.ConvertTime(UtcNow, TimeZone).DateTime;
}
