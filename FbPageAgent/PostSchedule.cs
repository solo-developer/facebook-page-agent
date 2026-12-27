using System.Globalization;
using Microsoft.Extensions.Options;

namespace FbPageAgent;

/// <summary>Answers "what time is it, and when are drafts and posts due?" from the current settings.</summary>
public sealed class PostSchedule(IOptionsMonitor<AgentOptions> options, TimeProvider timeProvider)
{
    private AgentOptions Settings => options.CurrentValue;

    public TimeOnly PostTime =>
        TimeOnly.TryParse(
            Settings.DailyPostTime,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var postTime)
            ? postTime
            : throw new InvalidOperationException(
                $"Agent:DailyPostTime must be a valid time such as 09:00; received '{Settings.DailyPostTime}'.");

    public TimeOnly DraftTime
    {
        get
        {
            if (Settings.DraftLeadMinutes < 0)
            {
                throw new InvalidOperationException("Agent:DraftLeadMinutes cannot be negative.");
            }

            // Drafts belong to one calendar day, so the lead time never reaches back past midnight.
            var postTime = PostTime;
            var lead = Settings.RequireApproval
                ? TimeSpan.FromMinutes(Settings.DraftLeadMinutes)
                : TimeSpan.Zero;
            return lead >= postTime.ToTimeSpan() ? TimeOnly.MinValue : postTime.Add(-lead);
        }
    }

    public TimeZoneInfo TimeZone => string.IsNullOrWhiteSpace(Settings.TimeZoneId)
        ? TimeZoneInfo.Local
        : TimeZoneInfo.FindSystemTimeZoneById(Settings.TimeZoneId);

    public DateTimeOffset UtcNow => timeProvider.GetUtcNow();
    public DateTime LocalNow => TimeZoneInfo.ConvertTime(UtcNow, TimeZone).DateTime;
}
