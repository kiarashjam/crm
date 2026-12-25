using ACI.Application.DTOs;

namespace ACI.Application.Services;

/// <summary>
/// The answers that a session of Claude's gets shorter than the person does: how many members owe
/// something stays, who and how much does not. The person sees that in the app, as before.
/// </summary>
public static class AssistantAnswers
{
    public static ClubTodayDto WithoutDebts(this ClubTodayDto day) => day with
    {
        OpenTabs = day.OpenTabs with { Totals = [], Items = [] },
        PastDue = day.PastDue with { Owed = [], ChargeItems = [], SubscriptionItems = [] },
    };

    /// <summary>The brief that went out this morning goes as a whole: it is one text, with the names in it.</summary>
    public static MorningBriefView WithoutDebts(this MorningBriefView brief) => new(
        brief.Now with { Sections = brief.Now.Sections.Select(s => s.Key == MorningBriefSection.Owing ? s with { Lines = [] } : s).ToList() },
        ThisMorning: null);

    public static PagedResult<TaskDto> WithoutDebts(this PagedResult<TaskDto> tasks) =>
        tasks with { Items = tasks.Items.Select(t => t.WithoutDebts()).ToList() };

    /// <summary>In the task that the club's rules make for a member at risk, the description says what they owe. The notes are what the team adds to it.</summary>
    public static TaskDto WithoutDebts(this TaskDto task) => task with { Description = null, Notes = null };
}
