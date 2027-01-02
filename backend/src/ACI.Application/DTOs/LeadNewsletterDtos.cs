using System.ComponentModel.DataAnnotations;
namespace ACI.Application.DTOs;

/// <summary>
/// Which leads a newsletter goes to. Empty lists mean every one; a lead always needs an
/// email address. Statuses and sources are matched by name, ignoring case.
/// </summary>
public sealed class NewsletterAudienceRequest
{
    /// <summary>Only leads in these statuses; none: every status.</summary>
    public List<string>? IncludeStatuses { get; set; }

    /// <summary>Never leads in these statuses ("Not interested", "Lost", "Converted").</summary>
    public List<string>? ExcludeStatuses { get; set; }

    /// <summary>Only leads from these sources; none: every source.</summary>
    public List<string>? Sources { get; set; }

    /// <summary>Only leads assigned to these people; none (and not <see cref="Unassigned"/>): anyone's.</summary>
    public List<Guid>? OwnerIds { get; set; }

    /// <summary>Leads assigned to nobody, besides any in <see cref="OwnerIds"/>.</summary>
    public bool Unassigned { get; set; }

    /// <summary>Created on or after this day (UTC).</summary>
    public DateOnly? CreatedFrom { get; set; }

    /// <summary>Created on or before this day (UTC).</summary>
    public DateOnly? CreatedTo { get; set; }

    /// <summary>Leads already converted into a contact or deal too. Off: they are left out.</summary>
    public bool IncludeConverted { get; set; }

    /// <summary>
    /// Only leads who read this language, "fr" or "en": the one set on them, else the
    /// workspace's (AppLanguages.ForLead). The others are left out as "other_language", so the
    /// French letter goes to French readers and the English one to English readers. None: everyone.
    /// </summary>
    public string? Language { get; set; }
}

/// <summary>A lead in the audience, or left out of it with why.</summary>
/// <param name="Reason">For one left out: "other_language", "no_email", "do_not_contact", "suppressed", "already_booked" or "duplicate".</param>
public sealed record NewsletterPersonDto(Guid LeadId, string Name, string? Email, string Status, string? Reason = null);

/// <summary>
/// Who a newsletter with these filters would reach now, counted by the server: the leads the
/// filters choose, how many get it, and how many are left out and why.
/// </summary>
/// <param name="Matching">Leads the filters choose.</param>
/// <param name="WillReceive">Emails that would go: one per lead, one per address.</param>
/// <param name="NoEmail">No usable email address.</param>
/// <param name="DoNotContact">Marked do not contact (an unsubscribe marks them so).</param>
/// <param name="Suppressed">Their address unsubscribed through the mail service, bounced or complained.</param>
/// <param name="Duplicates">Another chosen lead has the same address and gets the one email.</param>
/// <param name="AlreadyBooked">A meeting already booked and still to come.</param>
/// <param name="OtherLanguage">They read another language than the one asked for (<see cref="NewsletterAudienceRequest.Language"/>).</param>
/// <param name="Recipients">The first of those who get it, for the list's preview.</param>
/// <param name="LeftOut">The first of those left out, with why.</param>
/// <param name="MaxRecipients">The most one newsletter goes to.</param>
public sealed record NewsletterAudienceDto(
    int Matching, int WillReceive, int NoEmail, int DoNotContact, int Suppressed, int Duplicates,
    IReadOnlyList<NewsletterPersonDto> Recipients, IReadOnlyList<NewsletterPersonDto> LeftOut, int MaxRecipients, int AlreadyBooked = 0,
    int OtherLanguage = 0);

/// <summary>What a newsletter can do in this workspace: whether it can give each lead a booking link, and if not, why.</summary>
public sealed record NewsletterSetupDto(
    bool BookingLinkAvailable, string? BookingProblem, string? BookingPageUrl, IReadOnlyList<string> Fields,
    string? Workspace, string DefaultLanguage, string? FromName, string? ReplyTo, int MaxRecipients);

/// <summary>The email: its language, subject and HTML, with placeholders.</summary>
public class NewsletterEmailRequest
{
    public string? Language { get; set; }
    public string? Subject { get; set; }
    public string? Html { get; set; }

    /// <summary>The lead the preview or test is filled in for; none: a sample person.</summary>
    public Guid? SampleLeadId { get; set; }
}

/// <summary>The email, and who its test goes to.</summary>
public sealed class NewsletterTestRequest : NewsletterEmailRequest
{
    /// <summary>Where the test goes: anyone (a colleague, a second inbox); none: the sender's own address.</summary>
    [StringLength(254)] public string? To { get; set; }
}

/// <summary>The email as one lead will read it.</summary>
/// <param name="Text">The plain-text part that goes with it.</param>
/// <param name="Unknown">Placeholders nothing fills, as written.</param>
/// <param name="BookingProblem">Why {{bookingUrl}} cannot be filled, when the email uses it and it cannot.</param>
public sealed record NewsletterPreviewDto(
    string Subject, string Html, string Text, string SampleName, string? SampleEmail, string BookingCode,
    IReadOnlyList<string> Unknown, string? BookingProblem, string? FromName, string? ReplyTo);

/// <summary>
/// The newsletter to send: the email, the filters, and the id the browser made when Send was
/// pressed. The same id sent again sends nothing more.
/// </summary>
public sealed class NewsletterSendRequest : NewsletterEmailRequest
{
    public Guid SendId { get; set; }
    public NewsletterAudienceRequest? Audience { get; set; }

    /// <summary>How many the person confirmed it would go to: when the audience has changed since, nothing is sent.</summary>
    public int? ExpectedRecipients { get; set; }
}

/// <param name="Status">"sending" or "sent".</param>
/// <param name="AlreadySent">The id had been sent before: nothing more went.</param>
public sealed record NewsletterSendDto(Guid Id, string Status, int Recipients, int LeftOut, bool AlreadySent, DateTime CreatedAtUtc);

/// <param name="Status">"sent", or "queued" when the mail server could not take it yet and it is tried again.</param>
public sealed record NewsletterTestDto(string To, string Status);

/// <summary>
/// The invitation letter the newsletter dialog opens with, as the browser saved it for the
/// workspace: a JSON object the server keeps and hands back without reading it.
/// </summary>
/// <param name="Letter">The saved letter, or null: none saved, so the letter as it comes.</param>
public sealed record NewsletterLetterDto(string? Letter, DateTime? UpdatedAtUtc);

public sealed class NewsletterLetterRequest
{
    /// <summary>The letter as a JSON object, at most 60,000 characters. Null or empty forgets the saved one.</summary>
    public string? Letter { get; set; }
}

/// <summary>A meeting a lead asked for on the website, as the lead's page shows it.</summary>
/// <param name="OffsetMinutes">The offset the website gave the time in, to say it as the lead read it.</param>
/// <param name="MeetingType">"video", "address", "hotel", "in_person" or "phone"; null when the website did not say.</param>
/// <param name="Place">The address or hotel the person named.</param>
/// <param name="Status">"requested" (to approve or decline), "booked" (confirmed), "declined" or "cancelled".</param>
public sealed record LeadMeetingDto(
    Guid Id,
    Guid LeadId,
    string? Code,
    DateTime StartsAtUtc,
    int OffsetMinutes,
    int? DurationMinutes,
    string? MeetingType,
    string? Place,
    string Status,
    DateTime CreatedAtUtc,
    DateTime? DecidedAtUtc);

/// <summary>A request approved or declined here.</summary>
/// <param name="Emailed">Whether the website wrote to the person: the confirmation, or that the time could not be taken.</param>
/// <param name="Already">Whether this was its answer already, so that nothing happened now.</param>
public sealed record MeetingDecisionDto(LeadMeetingDto Meeting, bool Emailed, bool Already = false);

/// <summary>
/// A meeting asked for, approved, declined or cancelled on the workspace's website, as the
/// website posts it to /api/public/meetings, signed with the workspace's onboarding secret.
/// </summary>
public sealed class MeetingReportRequest
{
    public Guid? OrganizationId { get; set; }
    public Guid? LeadId { get; set; }
    public string? Code { get; set; }
    public string? BookingId { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Message { get; set; }

    /// <summary>ISO 8601 with its offset: "2026-12-03T14:30:00+01:00".</summary>
    public DateTimeOffset? StartsAt { get; set; }
    public int? DurationMinutes { get; set; }
    public string? Language { get; set; }

    /// <summary>
    /// How the person chose to meet: "video" (a video call), "address" (an address of their
    /// choosing), "hotel", "in_person" (at the club) or "phone" (a phone call). Left out: in
    /// person, as every booking was before the website offered a choice.
    /// </summary>
    public string? MeetingType { get; set; }

    /// <summary>The address or the hotel the person named, for "address" and "hotel".</summary>
    public string? Place { get; set; }

    /// <summary>
    /// "requested" (asked for, waiting for the team's answer), "booked" (approved: confirmed),
    /// "declined" or "cancelled". A website from before requests sends "booked" at once.
    /// </summary>
    public string? Status { get; set; }
}

/// <summary>What the CRM did with a report.</summary>
/// <param name="Result">
/// "requested" (a request recorded), "recorded" (a confirmed meeting recorded, or a request
/// now confirmed), "declined", "cancelled", "unchanged" (a repeat), or "test" (a test
/// email's invitation, recorded nowhere).
/// </param>
/// <param name="LeadCreated">No lead had the id or the email, so one was made.</param>
public sealed record MeetingReportReceipt(string Result, Guid? LeadId, Guid? ActivityId, bool LeadCreated = false);
