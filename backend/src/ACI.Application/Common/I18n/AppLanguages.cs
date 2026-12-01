using System.Globalization;

namespace ACI.Application.Common.I18n;

/// <summary>
/// The languages Cadence writes in: English, German (Swiss spelling) and French (as written in
/// Romandy). The app's own words are in the frontend's catalogues; what the server writes to a
/// member (statements, reminders, welcome and event emails, the QR-bill) is in
/// <see cref="MemberTexts"/>.
/// </summary>
public static class AppLanguages
{
    public const string English = "en";
    public const string German = "de";
    public const string French = "fr";

    /// <summary>Every language there is a catalogue for, English first.</summary>
    public static readonly IReadOnlyList<string> All = [English, German, French];

    /// <summary>
    /// One of ours from a language or locale name ("de-CH", "FR", "fr_ch"), or null for any other
    /// ("it-CH") and for nothing at all.
    /// </summary>
    public static string? Normalise(string? raw)
    {
        var code = (raw ?? "").Trim().ToLowerInvariant().Split('-', '_')[0];
        return All.Contains(code) ? code : null;
    }

    /// <summary>Whether a value sent for a language is one of ours or empty (no choice).</summary>
    public static bool IsValidChoice(string? raw) => string.IsNullOrWhiteSpace(raw) || Normalise(raw) != null;

    /// <summary>
    /// The language to write to someone in: their own when they have one, else the workspace's
    /// (from its locale: "fr-CH" writes French), else English.
    /// </summary>
    public static string Resolve(string? preferred, string? workspaceLocale) =>
        Normalise(preferred) ?? Normalise(workspaceLocale) ?? English;

    /// <summary>
    /// The language the club writes to a member in: the one set on the member, else English.
    /// </summary>
    /// <remarks>
    /// Not the workspace's locale: every member was written to in English before languages
    /// existed, and most workspaces still carry the de-CH locale they were created with, French
    /// clubs included, so falling back to it would switch every existing member's statements to
    /// German overnight. A member's language is set where they join instead: the member form
    /// offers the workspace's language first, an applicant's is the one they applied in.
    /// </remarks>
    public static string ForMember(string? preferred) => Normalise(preferred) ?? English;

    /// <summary>
    /// The language Cadence writes to a lead in: the one set on the lead, else the workspace's
    /// own (the language its welcome starts in, Settings › Welcome & portal), else French.
    /// </summary>
    /// <remarks>
    /// Not the workspace's locale, for the reason given on <see cref="ForMember"/>: most
    /// workspaces still carry the de-CH they were created with. The welcome's language is the
    /// one the team chose for the people it signs up, and is French until someone changes it,
    /// as the welcome and the meeting invitation already are.
    /// </remarks>
    public static string ForLead(string? preferred, string? workspaceDefault) =>
        Normalise(preferred) ?? Normalise(workspaceDefault) ?? French;

    /// <summary>
    /// The language a contract's emails are written to the person signing in: the one set on
    /// its lead, else the one of the club member they became, else the workspace's as for a lead.
    /// </summary>
    /// <remarks>
    /// The lead first, because that is where the team sets a person's language before there is
    /// any contract. A contract drafted on a deal alone has no lead; the member the deal made, if
    /// it made one, still says which language they read.
    /// </remarks>
    public static string ForContract(string? leadLanguage, string? memberLanguage, string? workspaceDefault) =>
        ForLead(Normalise(leadLanguage) ?? Normalise(memberLanguage), workspaceDefault);

    /// <summary>
    /// The culture dates are written in for a language and a workspace: the language with the
    /// workspace's region, so month names are the reader's and the order is the region's
    /// ("fr" in a de-CH workspace writes fr-CH).
    /// </summary>
    public static CultureInfo DateCulture(string language, string? workspaceLocale)
    {
        var region = RegionOf(workspaceLocale);
        if (region != null)
        {
            try
            {
                return CultureInfo.GetCultureInfo($"{language}-{region}", predefinedOnly: true);
            }
            catch (CultureNotFoundException)
            {
                // A language the region has no culture for: the language alone.
            }
        }
        try
        {
            return CultureInfo.GetCultureInfo(language);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private static string? RegionOf(string? locale)
    {
        var parts = (locale ?? "").Trim().Split('-', '_');
        return parts.Skip(1).FirstOrDefault(p => p.Length == 2 && p.All(char.IsLetter))?.ToUpperInvariant();
    }
}
