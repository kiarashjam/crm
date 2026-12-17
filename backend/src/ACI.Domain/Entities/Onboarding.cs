namespace ACI.Domain.Entities;

/// <summary>
/// Where an organization hands a new customer over when a lead becomes a deal, and the
/// welcome email that goes with them. One row per organization.
/// </summary>
/// <remarks>
/// The receiving system — a member portal, an onboarding tool — is the organization's
/// own: it gets a signed <c>deal.onboarding</c> event, does its part (opens an account,
/// sends the welcome email with its own links), and reports back on the handoff's
/// callback address. Cadence never sends the welcome email itself.
/// </remarks>
public class OnboardingSettings : Common.BaseEntity
{
    public Guid OrganizationId { get; set; }

    /// <summary>The https address the handoff is posted to. Empty turns handoffs off.</summary>
    public string? WebhookUrl { get; set; }

    /// <summary>
    /// Signs every handoff (X-Cadence-Signature-256), and gives each handoff the token its
    /// progress reports are posted with. Made by Cadence and shown once. The website signs
    /// what it posts back with it too: meetings booked (/api/public/meetings) and members'
    /// interests (/api/public/member-interests).
    /// </summary>
    public string? WebhookSecret { get; set; }

    /// <summary>Offered on by default when a lead is converted into a deal.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The welcome email in each language it is written in (see <see cref="OnboardingEmailVersion"/>).
    /// A handoff takes the one in its own language, else the one in <see cref="DefaultLanguage"/>,
    /// else the receiver's own design.
    /// </summary>
    public List<OnboardingEmailVersion> Emails { get; set; } = new();

    /// <summary>
    /// The welcome email's subject from before it had a version per language: now a copy of
    /// the default language's, kept so the release before this one still runs on the database
    /// (rolled back to, or during a deployment). Nothing here reads it; a later release drops it.
    /// </summary>
    public string? EmailSubject { get; set; }

    /// <summary>The welcome email's HTML from before languages, kept as <see cref="EmailSubject"/> is.</summary>
    public string? EmailHtml { get; set; }

    /// <summary>
    /// "fr" or "en": the language a handoff starts in, and the welcome email a handoff in a
    /// language with none of its own takes.
    /// </summary>
    public string DefaultLanguage { get; set; } = "fr";

    /// <summary>Whether a handoff also adds the person to the club's members here.</summary>
    public bool AddToClubMembers { get; set; } = true;

    /// <summary>
    /// Who the welcome email is from, as the person reads it. Empty: the organization's
    /// name. The portal sends it, through its own mail service, under this name.
    /// </summary>
    public string? SenderName { get; set; }

    /// <summary>
    /// The address it is from. The portal uses it only on a domain its mail service may
    /// send for; otherwise it sends from its own address, with replies coming here.
    /// Empty: the portal's own address.
    /// </summary>
    public string? SenderEmail { get; set; }

    /// <summary>Where replies go. Empty: the organization's sending address, if it has one.</summary>
    public string? ReplyTo { get; set; }

    /// <summary>
    /// The https page on the workspace's website where a lead books a meeting
    /// ("https://pavillon46.ch/rendez-vous"). A newsletter's {{bookingUrl}} is this page with
    /// the lead's own invitation (<c>?invite=…</c>), signed with <see cref="WebhookSecret"/>;
    /// the page posts the booking back to /api/public/meetings, signed the same way.
    /// Empty: newsletters cannot offer a booking link.
    /// </summary>
    public string? BookingPageUrl { get; set; }

    /// <summary>
    /// The invitation letter the Leads page's newsletter opens with, as the browser keeps it:
    /// a JSON object with its pictures and its words in each language. Saved once, so the
    /// pictures are uploaded and the words set a single time, not at every send. The server
    /// stores it and hands it back; it reads nothing in it. Null: the letter as it comes.
    /// </summary>
    public string? NewsletterLetterJson { get; set; }

    /// <summary>When that letter was last saved.</summary>
    public DateTime? NewsletterLetterUpdatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>
/// The welcome email in one language: its subject and HTML, with placeholders. A language
/// has one only when something is written for it; a handoff in a language without one never
/// takes another language's: it is refused while another language has one, and with none in
/// any language the receiver sends its own design.
/// </summary>
public class OnboardingEmailVersion : Common.BaseEntity
{
    public Guid OnboardingSettingsId { get; set; }

    /// <summary>"fr" or "en", as a handoff's language is.</summary>
    public string Language { get; set; } = string.Empty;

    /// <summary>The subject. Empty leaves it to the receiver.</summary>
    public string? Subject { get; set; }

    /// <summary>
    /// The email as HTML, pasted in or made in the simple editor. Empty leaves the email to
    /// the receiver's own design, with the welcome message in it.
    /// </summary>
    public string? Html { get; set; }
}

/// <summary>
/// One customer handed over when their lead became a deal: what was sent, and each step
/// since, as the receiving system reports it.
/// </summary>
public class DealOnboarding : Common.BaseEntity, Common.IVersioned
{
    public Guid OrganizationId { get; set; }
    public Guid DealId { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? ContactId { get; set; }

    /// <summary>The club member added here with the handoff, if one was.</summary>
    public Guid? ClubMemberId { get; set; }

    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }

    /// <summary>"fr" or "en".</summary>
    public string Language { get; set; } = "fr";

    /// <summary>The welcome message, as typed, plain text.</summary>
    public string? WelcomeMessage { get; set; }

    /// <summary>When the membership starts; null with <see cref="StartUndetermined"/> when it is not yet known.</summary>
    public DateTime? StartsOnUtc { get; set; }
    public bool StartUndetermined { get; set; }

    /// <summary>The subject as sent, Cadence's placeholders filled.</summary>
    public string? EmailSubject { get; set; }

    /// <summary>The email as sent, Cadence's placeholders filled and the receiver's left for it.</summary>
    public string? EmailHtml { get; set; }

    /// <summary><see cref="OnboardingStatuses"/>.</summary>
    public string Status { get; set; } = OnboardingStatuses.Queued;

    /// <summary>The outbox message carrying the latest attempt to hand it over.</summary>
    public Guid? OutboundMessageId { get; set; }

    /// <summary>The receiver's own id for the account it opened, once it says.</summary>
    public string? ExternalAccountId { get; set; }

    /// <summary>The steps so far, oldest first, as JSON (see OnboardingStep in the application layer).</summary>
    public string StepsJson { get; set; } = "[]";

    public DateTime CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// Changes on every save: two reports from the receiver landing together are both
    /// kept, the second read again and applied on top, not one written over the other.
    /// </summary>
    public Guid Version { get; set; }
}

/// <summary>Where a handoff has got to.</summary>
public static class OnboardingStatuses
{
    /// <summary>Waiting to be posted, or being retried.</summary>
    public const string Queued = "queued";
    /// <summary>The receiver took it (answered 2xx) and has not reported yet.</summary>
    public const string Delivered = "delivered";
    /// <summary>The receiver opened or found the person's account.</summary>
    public const string AccountReady = "account_ready";
    /// <summary>The receiver sent the welcome email.</summary>
    public const string Welcomed = "welcomed";
    /// <summary>The person set their password: they are in.</summary>
    public const string Active = "active";
    /// <summary>It could not be handed over, or the receiver reported a failure.</summary>
    public const string Failed = "failed";
}
