namespace ACI.Application.DTOs;

/// <summary>
/// The welcome email in one language. Neither a subject nor HTML: the language has none of
/// its own, and a handoff in it never takes another language's (it is refused while another
/// language has one; with none in any language, the receiver sends its own design).
/// </summary>
public sealed record OnboardingEmailDto(string Language, string? Subject, string? Html);

/// <summary>
/// Where the workspace hands new customers over. The secret is never read back: only
/// whether there is one, and its last four characters to tell secrets apart.
/// </summary>
/// <param name="EmailSubject">The default language's welcome email: its subject (see <paramref name="Emails"/> for every language).</param>
/// <param name="EmailHtml">The default language's welcome email: its HTML.</param>
/// <param name="Emails">The welcome email in each language it is written in, the default language first.</param>
public sealed record OnboardingSettingsDto(
    string? WebhookUrl,
    bool HasSecret,
    string? SecretHint,
    bool Enabled,
    string? EmailSubject,
    string? EmailHtml,
    string DefaultLanguage,
    bool AddToClubMembers,
    bool Configured,
    DateTime? UpdatedAtUtc,
    IReadOnlyList<string> CadenceFields,
    IReadOnlyList<string> ReceiverFields,
    string? SenderName = null,
    string? SenderEmail = null,
    string? ReplyTo = null,
    /// <summary>What an empty sender name means: the organization's name.</summary>
    string? DefaultSenderName = null,
    /// <summary>What an empty reply-to means: the organization's sending address, when it has one.</summary>
    string? DefaultReplyTo = null,
    /// <summary>The website's page where a lead books a meeting, with their invitation from a newsletter.</summary>
    string? BookingPageUrl = null,
    IReadOnlyList<OnboardingEmailDto>? Emails = null);

public sealed class SaveOnboardingSettingsRequest
{
    public string? WebhookUrl { get; set; }
    public bool? Enabled { get; set; }

    /// <summary>
    /// The welcome email in every language, as the settings page sends it: a language left out,
    /// or with neither a subject nor HTML, has none of its own. Left out (null), the default
    /// language's is <see cref="EmailSubject"/> and <see cref="EmailHtml"/>, as before languages.
    /// </summary>
    public List<OnboardingEmailDto>? Emails { get; set; }

    /// <summary>The default language's subject, when <see cref="Emails"/> is left out.</summary>
    public string? EmailSubject { get; set; }
    /// <summary>The default language's HTML, when <see cref="Emails"/> is left out.</summary>
    public string? EmailHtml { get; set; }
    public string? DefaultLanguage { get; set; }
    public bool? AddToClubMembers { get; set; }
    public string? SenderName { get; set; }
    public string? SenderEmail { get; set; }
    public string? ReplyTo { get; set; }

    /// <summary>The meeting booking page (https). Left out (null): kept as it is; empty: taken away.</summary>
    public string? BookingPageUrl { get; set; }
}

/// <summary>A new signing secret, shown this once.</summary>
public sealed record OnboardingSecretDto(string Secret);

/// <summary>The language a welcome for a deal's person starts in: theirs (set on their lead), else the workspace's.</summary>
/// <param name="Language">"fr" or "en".</param>
/// <param name="FromLead">True when it is the language set on their lead.</param>
public sealed record OnboardingLanguageDto(string Language, bool FromLead);

/// <summary>What the receiver answered to a signed test post, and who it says it sends from.</summary>
/// <param name="CallbackProblem">Why the portal could not report a handoff's progress back here, or null.</param>
public sealed record OnboardingPingDto(bool Ok, int? StatusCode, string? Error, string? FromName = null, string? FromEmail = null, string? CallbackProblem = null);

/// <summary>
/// The welcome email for someone, before it goes. With a deal, the person is the deal's
/// contact; without one (a lead about to be converted), the name, email and company sent.
/// A subject or HTML left out uses the workspace's template, unless <see cref="EmailAsGiven"/>.
/// </summary>
public class OnboardingPreviewRequest
{
    public Guid? DealId { get; set; }
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Company { get; set; }
    public string? DealName { get; set; }
    public string? WelcomeMessage { get; set; }
    public DateTime? StartsOnUtc { get; set; }
    public bool StartUndetermined { get; set; }
    public string? Language { get; set; }
    public string? EmailSubject { get; set; }
    public string? EmailHtml { get; set; }
    /// <summary>
    /// The subject and HTML are the email as it stands (the settings page, before it is saved):
    /// one left out is empty, and is not taken from the workspace's saved email. Whether the
    /// language has an email at all still goes by what is saved.
    /// </summary>
    public bool EmailAsGiven { get; set; }
}

/// <summary>
/// A test of the welcome email: as <see cref="OnboardingPreviewRequest"/> shows it, sent to
/// <see cref="To"/> (or, left out, to whoever asks) to see how it looks in a mail app.
/// </summary>
public sealed class OnboardingTestEmailRequest : OnboardingPreviewRequest
{
    public string? To { get; set; }
}

/// <param name="To">Where the test went.</param>
/// <param name="Status">"sent", or "queued" when the mail server could not take it yet and it is tried again.</param>
public sealed record OnboardingTestEmailDto(string To, string Status);

/// <param name="UsesReceiverDesign">No HTML of the workspace's own: the receiver sends its own design, with the welcome message in it, and Html is a stand-in for it.</param>
/// <param name="Unknown">Placeholders nobody fills, as written.</param>
public sealed record OnboardingPreviewDto(
    string Subject, string Html, bool UsesReceiverDesign, IReadOnlyList<string> Unknown,
    /// <summary>Who it will be from, as far as CadenceE knows: the name, and the address asked for (or none, the portal's own).</summary>
    string? FromName = null, string? FromEmail = null, string? ReplyTo = null);

/// <summary>Hand a deal's contact over to the workspace's portal.</summary>
public sealed class StartOnboardingRequest
{
    /// <summary>The lead the deal came from, for the record.</summary>
    public Guid? LeadId { get; set; }
    public string? WelcomeMessage { get; set; }
    /// <summary>When the membership starts. Left out, the start is still to be decided.</summary>
    public DateTime? StartsOnUtc { get; set; }
    public bool StartUndetermined { get; set; }
    public string? Language { get; set; }
    /// <summary>This email's own subject and HTML; left out, the workspace's template.</summary>
    public string? EmailSubject { get; set; }
    public string? EmailHtml { get; set; }
    /// <summary>Also add them to the club's members here; left out, the workspace's setting.</summary>
    public bool? AddToClubMembers { get; set; }
}

public sealed record OnboardingStepDto(string Key, DateTime AtUtc, string? Detail);

/// <summary>The outbox's attempts at handing it over.</summary>
public sealed record OnboardingDeliveryDto(
    string Status, int Attempts, int? LastStatusCode, string? LastError, DateTime? SentAtUtc, DateTime? NextAttemptAtUtc);

public sealed record OnboardingDto(
    Guid Id,
    Guid DealId,
    Guid? LeadId,
    Guid? ContactId,
    Guid? ClubMemberId,
    string Name,
    string Email,
    string Language,
    string? WelcomeMessage,
    DateTime? StartsOnUtc,
    bool StartUndetermined,
    string Status,
    IReadOnlyList<OnboardingStepDto> Steps,
    OnboardingDeliveryDto? Delivery,
    string? ExternalAccountId,
    bool CanResend,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

/// <summary>
/// The receiving system's report on one handoff, posted to the callback address it was
/// given with <c>Authorization: Bearer &lt;callback.token&gt;</c>.
/// </summary>
public sealed class OnboardingReportRequest
{
    /// <summary>account_created, account_existing, email_sent, email_failed, password_set or failed.</summary>
    public string? Event { get; set; }
    /// <summary>The receiver's own id for the person's account.</summary>
    public string? AccountId { get; set; }
    /// <summary>A short note for the team: why it failed, say. Never a secret.</summary>
    public string? Message { get; set; }
    public DateTime? OccurredAtUtc { get; set; }
}

public sealed record OnboardingReportReceipt(Guid Id, string Status);
