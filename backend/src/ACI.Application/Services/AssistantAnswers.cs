namespace ACI.Application.Services;

/// <summary>
/// The two answers that a session of Claude's gets shorter than the person does: how many members owe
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
}
