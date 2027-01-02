using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.Configuration;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace ACI.Application.Services;

/// <summary>
/// Welcoming a new customer: when a lead becomes a deal, the person is handed to the
/// workspace's own portal, which opens their account and sends the welcome email, and
/// reports each step back here.
/// </summary>
public interface IOnboardingService
{
    Task<Result<OnboardingSettingsDto>> GetSettingsAsync(Guid organizationId, CancellationToken ct = default);
    Task<Result<OnboardingSettingsDto>> SaveSettingsAsync(Guid organizationId, Guid userId, SaveOnboardingSettingsRequest request, CancellationToken ct = default);
    Task<Result<OnboardingSecretDto>> NewSecretAsync(Guid organizationId, Guid userId, CancellationToken ct = default);
    Task<Result<OnboardingPingDto>> PingAsync(Guid organizationId, Guid userId, CancellationToken ct = default);
    Task<Result<OnboardingPreviewDto>> PreviewAsync(Guid organizationId, Guid userId, OnboardingPreviewRequest request, CancellationToken ct = default);

    /// <summary>
    /// The welcome email as the preview shows it, for its sample member, sent by this CRM's own
    /// mail to an address someone chose, marked as a test, to see how it looks in a mail app.
    /// </summary>
    Task<Result<OnboardingTestEmailDto>> SendTestEmailAsync(Guid organizationId, Guid userId, OnboardingTestEmailRequest request, CancellationToken ct = default);
    Task<Result<OnboardingDto>> StartAsync(Guid dealId, Guid organizationId, Guid userId, StartOnboardingRequest request, CancellationToken ct = default);
    Task<Result<IReadOnlyList<OnboardingDto>>> ForDealAsync(Guid dealId, Guid organizationId, Guid userId, CancellationToken ct = default);

    /// <summary>The language a welcome for the deal's person starts in, as a handoff with none chosen would be sent.</summary>
    Task<Result<OnboardingLanguageDto>> LanguageForDealAsync(Guid dealId, Guid organizationId, Guid userId, CancellationToken ct = default);
    Task<Result<OnboardingDto>> ResendAsync(Guid id, Guid organizationId, Guid userId, CancellationToken ct = default);

    /// <summary>A report from the receiving system, which proves itself with the handoff's callback token.</summary>
    Task<Result<OnboardingReportReceipt>> ReportAsync(Guid id, string? token, OnboardingReportRequest request, CancellationToken ct = default);
}

public sealed class OnboardingService : IOnboardingService
{
    public const string HandoffEvent = "deal.onboarding";
    public const string PingEvent = "onboarding.ping";

    /// <summary>A designed email runs to tens of kilobytes; a pasted page with images inlined, more. This is plenty.</summary>
    internal const int MaxHtml = 200_000;
    internal const int MaxSubject = 300;
    internal const int MaxMessage = 4000;
    /// <summary>A handoff resent and reported on many times still keeps a readable history.</summary>
    internal const int MaxSteps = 60;

    /// <summary>What a receiver may report, and where each one leaves the handoff.</summary>
    private static readonly Dictionary<string, string> Reports = new(StringComparer.Ordinal)
    {
        ["account_created"] = OnboardingStatuses.AccountReady,
        ["account_existing"] = OnboardingStatuses.AccountReady,
        ["email_sent"] = OnboardingStatuses.Welcomed,
        ["password_set"] = OnboardingStatuses.Active,
        ["email_failed"] = OnboardingStatuses.Failed,
        ["failed"] = OnboardingStatuses.Failed,
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IOnboardingRepository _onboarding;
    private readonly IOrganizationRepository _organizations;
    private readonly IDealService _deals;
    private readonly IContactRepository _contacts;
    private readonly IClubService _club;
    private readonly IUserRepository _users;
    private readonly IOutboxRepository _outbox;
    private readonly IOutboxSignal _signal;
    private readonly IWebhookTransport _transport;
    private readonly IActivityService _activities;
    private readonly ITenantContext _tenant;
    private readonly IPublicAddress _address;
    private readonly IWorkspaceModules _modules;
    private readonly IWorkspaceRecords _records;
    private readonly ILogger<OnboardingService> _logger;
    private readonly IOutbox? _mailer;
    /// <summary>Carries the converted lead's tags and field values onto the member a handoff makes.</summary>
    private readonly ILeadToMemberCopy? _leadCopy;

    public OnboardingService(
        IOnboardingRepository onboarding,
        IOrganizationRepository organizations,
        IDealService deals,
        IContactRepository contacts,
        IClubService club,
        IUserRepository users,
        IOutboxRepository outbox,
        IOutboxSignal signal,
        IWebhookTransport transport,
        IActivityService activities,
        ITenantContext tenant,
        IPublicAddress address,
        IWorkspaceModules modules,
        IWorkspaceRecords records,
        ILogger<OnboardingService> logger,
        IOutbox? mailer = null,
        ILeadToMemberCopy? leadCopy = null)
    {
        _mailer = mailer;
        _leadCopy = leadCopy;
        _address = address;
        _onboarding = onboarding;
        _organizations = organizations;
        _deals = deals;
        _contacts = contacts;
        _club = club;
        _users = users;
        _outbox = outbox;
        _signal = signal;
        _transport = transport;
        _activities = activities;
        _tenant = tenant;
        _modules = modules;
        _records = records;
        _logger = logger;
    }

    // ── Settings ──────────────────────────────────────────────────────────────

    public async Task<Result<OnboardingSettingsDto>> GetSettingsAsync(Guid organizationId, CancellationToken ct = default) =>
        ToDto(await _onboarding.GetSettingsAsync(organizationId, ct), await _organizations.GetByIdAsync(organizationId, ct));

    public async Task<Result<OnboardingSettingsDto>> SaveSettingsAsync(Guid organizationId, Guid userId, SaveOnboardingSettingsRequest request, CancellationToken ct = default)
    {
        if (!await _organizations.HasPermissionAsync(userId, organizationId, MemberPermissions.ManageSettings, ct))
            return DomainErrors.Permission.Missing(MemberPermissions.ManageSettings);

        var url = request.WebhookUrl?.Trim() ?? "";
        if (url.Length > 0 && AddressProblem(url) is { } problem) return new Error("Onboarding.WebhookUrl", problem);
        if (url.Length > 500) return new Error("Onboarding.WebhookUrl", "The address can be at most 500 characters.");
        if (request.DefaultLanguage != null && Language(request.DefaultLanguage) == null)
            return new Error("Onboarding.Language", "The language is \"fr\" or \"en\".");
        if (request.Emails != null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var email in request.Emails)
            {
                if (Language(email?.Language) is not { } language)
                    return new Error("Onboarding.Language", "Each welcome email's language is \"fr\" or \"en\".");
                if (!seen.Add(language))
                    return new Error("Onboarding.Language", $"There is one welcome email in {LanguageName(language)}, not two.");
                if (EmailProblem(email!.Subject, email.Html) is { } emailProblem)
                    return emailProblem with { Description = $"The {LanguageName(language)} welcome email: {emailProblem.Description}" };
            }
        }
        else if (EmailProblem(request.EmailSubject, request.EmailHtml) is { } emailProblem)
        {
            return emailProblem;
        }
        if (Blank(request.SenderName) is { } senderName && (senderName.Length > 100 || senderName.Any(char.IsControl)))
            return new Error("Onboarding.Sender", "The sender's name can be at most 100 characters, on one line.");
        if (Blank(request.SenderEmail) is { } senderEmail && !IsEmail(senderEmail))
            return new Error("Onboarding.Sender", "The from address is not an email address.");
        if (Blank(request.ReplyTo) is { } replyTo && !IsEmail(replyTo))
            return new Error("Onboarding.Sender", "The reply-to address is not an email address.");
        if (Blank(request.BookingPageUrl) is { } bookingPage && BookingPageProblem(bookingPage) is { } bookingProblem)
            return new Error("Onboarding.BookingPage", bookingProblem);

        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        if (settings == null)
        {
            settings = new OnboardingSettings { Id = Guid.NewGuid(), OrganizationId = organizationId };
            _onboarding.AddSettings(settings);
        }
        settings.WebhookUrl = url.Length == 0 ? null : url;
        if (request.Enabled is bool enabled) settings.Enabled = enabled;
        if (request.DefaultLanguage != null) settings.DefaultLanguage = Language(request.DefaultLanguage)!;

        // The welcome email in each language. From a client that knows only one email, it is
        // the default language's, and the other languages' stay as they are.
        var wanted = request.Emails?.Select(e => (Language: Language(e.Language)!, e.Subject, e.Html)).ToList()
            ?? settings.Emails.Where(v => v.Language != settings.DefaultLanguage).Select(v => (v.Language, v.Subject, v.Html))
                .Append((settings.DefaultLanguage, request.EmailSubject, request.EmailHtml))
                .ToList();
        var emails = wanted
            .Where(e => Blank(e.Subject) != null || !string.IsNullOrWhiteSpace(e.Html))
            .Select(e => new OnboardingEmailVersion
            {
                Id = Guid.NewGuid(),
                Language = e.Language,
                Subject = Blank(e.Subject),
                Html = string.IsNullOrWhiteSpace(e.Html) ? null : OnboardingTemplate.RebaseOwnImages(e.Html, _address.ApiBaseUrl),
            })
            .ToList();
        _onboarding.SetEmails(settings, emails);
        // The release before this one reads the one email it knew: the default language's.
        var standing = emails.FirstOrDefault(e => e.Language == settings.DefaultLanguage);
        settings.EmailSubject = standing?.Subject;
        settings.EmailHtml = standing?.Html;
        if (request.AddToClubMembers is bool add) settings.AddToClubMembers = add;
        settings.SenderName = Blank(request.SenderName);
        settings.SenderEmail = Blank(request.SenderEmail)?.ToLowerInvariant();
        settings.ReplyTo = Blank(request.ReplyTo)?.ToLowerInvariant();
        if (request.BookingPageUrl != null) settings.BookingPageUrl = Blank(request.BookingPageUrl);
        settings.UpdatedAtUtc = DateTime.UtcNow;
        settings.UpdatedByUserId = userId;
        await _onboarding.SaveAsync(ct);
        return ToDto(settings, await _organizations.GetByIdAsync(organizationId, ct));
    }

    public async Task<Result<OnboardingSecretDto>> NewSecretAsync(Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        if (!await _organizations.HasPermissionAsync(userId, organizationId, MemberPermissions.ManageSettings, ct))
            return DomainErrors.Permission.Missing(MemberPermissions.ManageSettings);
        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        if (settings == null)
        {
            settings = new OnboardingSettings { Id = Guid.NewGuid(), OrganizationId = organizationId };
            _onboarding.AddSettings(settings);
        }
        var secret = WebhookSigning.NewSecret();
        settings.WebhookSecret = secret;
        settings.UpdatedAtUtc = DateTime.UtcNow;
        settings.UpdatedByUserId = userId;
        await _onboarding.SaveAsync(ct);
        return new OnboardingSecretDto(secret);
    }

    public async Task<Result<OnboardingPingDto>> PingAsync(Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        if (!await _organizations.HasPermissionAsync(userId, organizationId, MemberPermissions.ManageSettings, ct))
            return DomainErrors.Permission.Missing(MemberPermissions.ManageSettings);
        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        if (NotSetUp(settings) is { } notSetUp) return notSetUp;
        if (AddressProblem(settings!.WebhookUrl!) is { } problem) return new Error("Onboarding.WebhookUrl", problem);

        var workspace = await _organizations.GetByIdAsync(organizationId, ct);
        var now = DateTime.UtcNow;
        var id = Guid.NewGuid();
        var body = JsonSerializer.Serialize(new
        {
            eventName = PingEvent,
            payload = new { version = 1, workspace = new { id = organizationId, name = workspace?.Name } },
            sentAtUtc = now,
            id,
            organizationId,
            occurredAtUtc = now,
        });
        var answer = await _transport.PostAsync(new Uri(settings.WebhookUrl!.Trim()), body, Headers(PingEvent, id, settings.WebhookSecret!, body), ct);
        if (!answer.Succeeded)
            return new OnboardingPingDto(false, answer.StatusCode, answer.Error ?? $"The portal answered {answer.StatusCode}.");
        // A portal may say who its email goes out from: { "from": { "name", "email" } }.
        string? fromName = null, fromEmail = null;
        try
        {
            using var said = JsonDocument.Parse(answer.Body ?? "{}");
            if (said.RootElement.ValueKind == JsonValueKind.Object
                && said.RootElement.TryGetProperty("from", out var from) && from.ValueKind == JsonValueKind.Object)
            {
                fromName = Clip(Text(from, "name"), 100);
                fromEmail = Text(from, "email") is { } e && IsEmail(e) ? e : null;
            }
        }
        catch (JsonException)
        {
            // Not JSON, or not this: the portal took the ping, which is what was asked.
        }
        return new OnboardingPingDto(true, answer.StatusCode, null, fromName, fromEmail, CallbackProblem());
    }

    /// <summary>Where the portal reports a handoff's progress.</summary>
    private string CallbackUrl(Guid onboardingId) => $"{_address.ApiBaseUrl}/api/public/onboarding/{onboardingId:D}/events";

    /// <summary>
    /// Why the portal could not report back, or null: it posts only to an https address
    /// on the internet, and refuses a handoff that names another.
    /// </summary>
    private string? CallbackProblem()
    {
        var origin = _address.ApiBaseUrl;
        return origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && PublicAddresses.IsPublic(origin)
            ? null
            : $"The portal reports back only to an https address on the internet, and this CRM's address is {origin}. "
              + "Set Email__ApiBaseUrl on the server to its public https address, or the portal will refuse each handoff.";
    }

    // ── Preview ───────────────────────────────────────────────────────────────

    public async Task<Result<OnboardingPreviewDto>> PreviewAsync(Guid organizationId, Guid userId, OnboardingPreviewRequest request, CancellationToken ct = default)
    {
        if (Problem(request.WelcomeMessage, request.EmailSubject, request.EmailHtml, request.StartsOnUtc) is { } problem) return problem;
        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        // As the handoff will be: the language asked for, else the one on the person's lead, else the workspace's.
        var leadLanguage = request.DealId is Guid forDeal ? await _onboarding.LeadLanguageAsync(organizationId, forDeal, null, ct) : null;
        var language = Language(request.Language) ?? Language(leadLanguage) ?? settings?.DefaultLanguage ?? "fr";

        string name = request.Name?.Trim() ?? "", email = request.Email?.Trim() ?? "";
        string? company = request.Company, dealName = request.DealName;
        if (request.DealId is Guid dealId)
        {
            var person = await PersonAsync(dealId, organizationId, userId, ct);
            if (person.IsFailure) return person.Error;
            (name, email, company, dealName) = (person.Value.Name, person.Value.Email, person.Value.Company, person.Value.Deal.Name);
        }

        var values = await ValuesAsync(organizationId, userId, name, email, company, dealName, request.WelcomeMessage,
            request.StartsOnUtc, request.StartUndetermined, language, ct);
        // Unless it is given an email of its own: the workspace's in this language. Written in
        // another language only, it is refused, as the handoff would be.
        if (MissingLanguageError(settings, language, request.EmailHtml) is { } missing) return missing;
        // Given as it stands (the settings page, before saving), what it leaves empty is empty:
        // the default subject, the receiver's design. Not the saved email, as if it were this one.
        var template = request.EmailAsGiven ? null : WelcomeEmailFor(settings, language);
        var subjectTemplate = Blank(request.EmailSubject) ?? template?.Subject;
        var htmlTemplate = string.IsNullOrWhiteSpace(request.EmailHtml) ? template?.Html : request.EmailHtml;

        var sender = Sender(settings, await _organizations.GetByIdAsync(organizationId, ct));
        var subject = OnboardingTemplate.Fill(subjectTemplate ?? DefaultSubject(language, values.Workspace), values, html: false, out var unknownInSubject);
        if (string.IsNullOrWhiteSpace(htmlTemplate))
        {
            return new OnboardingPreviewDto(subject, StandIn(values, language), UsesReceiverDesign: true, unknownInSubject,
                sender.Name, sender.Email, sender.ReplyTo);
        }
        var html = OnboardingTemplate.Fill(OnboardingTemplate.RebaseOwnImages(htmlTemplate, _address.ApiBaseUrl), values, html: true, out var unknownInHtml);
        return new OnboardingPreviewDto(
            OnboardingTemplate.WithSampleReceiverValues(subject, values.Email, html: false),
            OnboardingTemplate.WithSampleReceiverValues(html, values.Email, html: true),
            UsesReceiverDesign: false,
            unknownInSubject.Concat(unknownInHtml).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            sender.Name, sender.Email, sender.ReplyTo);
    }

    // ── A test of the email ───────────────────────────────────────────────────

    public async Task<Result<OnboardingTestEmailDto>> SendTestEmailAsync(Guid organizationId, Guid userId, OnboardingTestEmailRequest request, CancellationToken ct = default)
    {
        if (_mailer == null) return new Error("Email.NotConfigured", "Sending email is not set up on the server yet.");
        var to = request.To?.Trim() ?? "";
        if (to.Length == 0) to = (await _users.GetByIdAsync(userId, ct))?.Email?.Trim() ?? "";
        if (!IsEmail(to)) return new Error("Onboarding.TestAddress", "Enter the email address to send the test to.");

        var preview = await PreviewAsync(organizationId, userId, request, ct);
        if (preview.IsFailure) return preview.Error;
        var email = preview.Value;
        // Sent with a blank in it, the test would show the email as it never goes.
        if (email.Unknown.Count > 0) return Unknown(email.Unknown);

        var french = (Language(request.Language) ?? "fr") == "fr";
        var note = french
            ? "Ceci est un test de votre e-mail de bienvenue, pour un membre fictif. Ses liens sont des exemples."
            : "This is a test of your welcome email, for a sample member. Its links are examples.";
        var queued = await _mailer.QueueEmailAsync(new OutboundEmailRequest
        {
            OrganizationId = organizationId,
            Source = OutboundSources.WelcomeTest,
            To = [to],
            Language = french ? "fr" : "en",
            Subject = $"[Test] {email.Subject}",
            Body = $"{note}\n\n{OnboardingTemplate.PlainText(email.Html)}",
            Html = OnboardingTemplate.WithBanner(email.Html, note),
            // As the welcome goes: under its sender's name, with replies where its replies go.
            FromName = email.FromName,
            FromAddress = email.FromEmail,
            ReplyTo = email.ReplyTo,
            CreatedByUserId = userId,
            ReplyToUserId = userId,
            ForOwnTeam = true,
            PersonWaiting = true,
        }, ct);
        if (queued.IsFailure) return queued.Error;

        // Not the request's token: a browser that hangs up must not cut the attempt off halfway.
        var attempt = await _mailer.SendNowAsync(queued.Value, CancellationToken.None);
        return attempt.Result switch
        {
            OutboxAttemptResult.NotConfigured => new Error("Email.NotConfigured", "Sending email is not set up on the server yet."),
            OutboxAttemptResult.Suppressed => new Error(attempt.Code ?? "Email.Suppressed", attempt.Error ?? $"{to} is on the suppression list, so the test was not sent."),
            OutboxAttemptResult.Failed => new Error("Email.SendFailed", $"The test was not sent. {attempt.Error ?? "The mail server refused it."}"),
            _ => new OnboardingTestEmailDto(to, attempt.Result == OutboxAttemptResult.Sent ? "sent" : "queued"),
        };
    }

    // ── Handing over ──────────────────────────────────────────────────────────

    public async Task<Result<OnboardingDto>> StartAsync(Guid dealId, Guid organizationId, Guid userId, StartOnboardingRequest request, CancellationToken ct = default)
    {
        if (Problem(request.WelcomeMessage, request.EmailSubject, request.EmailHtml, request.StartsOnUtc) is { } problem) return problem;
        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        if (NotSetUp(settings) is { } notSetUp) return notSetUp;

        var found = await PersonAsync(dealId, organizationId, userId, ct);
        if (found.IsFailure) return found.Error;
        var links = await _records.CheckLinksAsync(userId, organizationId, new RecordLinks { LeadId = request.LeadId }, ct);
        if (links.IsFailure) return links.Error;
        var person = found.Value;
        if (string.IsNullOrWhiteSpace(person.Email))
            return new Error("Onboarding.NoEmail", "The deal's contact has no email address to welcome them at.");

        // One handoff per deal: a second would open a second account, or send a second
        // welcome. Sending again is Resend, on the handoff there is.
        var earlier = await _onboarding.ForDealAsync(dealId, organizationId, ct);
        if (earlier.FirstOrDefault() is { } last)
            return new Error("Onboarding.AlreadyExists",
                $"This deal was handed over on {last.CreatedAtUtc:d MMM yyyy}. Resend it from the deal instead.");

        // The language the person reads, set on their lead: the welcome is in it unless another
        // was chosen (the welcome is French or English), and the member it makes is written to in it.
        var leadLanguage = await _onboarding.LeadLanguageAsync(organizationId, dealId, request.LeadId, ct);
        var language = Language(request.Language) ?? Language(leadLanguage) ?? settings!.DefaultLanguage;
        var startsOn = request.StartsOnUtc?.Date;
        // A date, or still to be decided: one or the other, never neither.
        var undetermined = startsOn == null;
        var values = await ValuesAsync(organizationId, userId, person.Name, person.Email, person.Company, person.Deal.Name,
            request.WelcomeMessage, startsOn, undetermined, language, ct);

        // This handoff's own email, else the workspace's in the handoff's language, else none and
        // the portal sends its own design. Never the letter of another language: a workspace that
        // wrote its welcome in French only is told so, and chooses.
        if (MissingLanguageError(settings, language, request.EmailHtml) is { } missing) return missing;
        var template = WelcomeEmailFor(settings, language);
        var subjectTemplate = Blank(request.EmailSubject) ?? template?.Subject;
        var htmlTemplate = string.IsNullOrWhiteSpace(request.EmailHtml) ? template?.Html : request.EmailHtml;
        string? subject = null, html = null;
        var unknown = new List<string>();
        if (subjectTemplate != null)
        {
            subject = OnboardingTemplate.Fill(subjectTemplate, values, html: false, out var u);
            unknown.AddRange(u);
        }
        if (!string.IsNullOrWhiteSpace(htmlTemplate))
        {
            html = OnboardingTemplate.Fill(OnboardingTemplate.RebaseOwnImages(htmlTemplate, _address.ApiBaseUrl), values, html: true, out var u);
            unknown.AddRange(u);
        }
        if (unknown.Count > 0) return Unknown(unknown.Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        var now = DateTime.UtcNow;
        var onboarding = new DealOnboarding
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            DealId = dealId,
            LeadId = request.LeadId,
            ContactId = person.ContactId,
            Name = Clip(person.Name, 200)!,
            Email = Clip(person.Email, 256)!,
            Phone = Clip(person.Phone, 64),
            Language = language,
            WelcomeMessage = Blank(request.WelcomeMessage),
            StartsOnUtc = startsOn,
            StartUndetermined = undetermined,
            EmailSubject = subject,
            EmailHtml = html,
            Status = OnboardingStatuses.Queued,
            CreatedAtUtc = now,
            CreatedByUserId = userId,
            UpdatedAtUtc = now,
        };
        AddStep(onboarding, "queued", now, null);

        // A workspace that has turned its club off has no members list to show them on: they
        // would be kept where nobody sees them. The handoff, which is what was asked for, goes on.
        if ((request.AddToClubMembers ?? settings!.AddToClubMembers) && await _modules.IsOnAsync(organizationId, WorkspaceModules.Club, ct))
            onboarding.ClubMemberId = await JoinClubAsync(onboarding, person, userId, leadLanguage, ct);

        _onboarding.Add(onboarding);
        await _onboarding.SaveAsync(ct);
        // The lead's tags and field values go onto the member the handoff made (once per member).
        if (onboarding.ClubMemberId is Guid memberId) await CopyLeadDetailsAsync(onboarding, memberId, userId);

        var message = await QueueAsync(onboarding, person, settings!, values, ct);
        await NoteAsync(onboarding, "Welcome & portal: handed over",
            $"{onboarding.Name} was handed to the portal to open their account and send the welcome email. Starts: {OnboardingTemplate.StartDate(startsOn, undetermined, "en")}.", ct);
        return ToDto(onboarding, message);
    }

    public async Task<Result<OnboardingDto>> ResendAsync(Guid id, Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        var onboarding = await _onboarding.GetAsync(id, organizationId, ct);
        if (onboarding == null) return new Error("Onboarding.NotFound", "That handoff was not found.");
        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        if (NotSetUp(settings) is { } notSetUp) return notSetUp;
        var messages = await _onboarding.MessagesAsync(Ids(onboarding), ct);
        var message = onboarding.OutboundMessageId is Guid mid ? messages.GetValueOrDefault(mid) : null;
        if (message?.Status == OutboundStatuses.Queued)
            return new Error("Onboarding.Conflict", "It is still being handed over; the portal has not answered yet.");
        if (onboarding.Status == OnboardingStatuses.Active)
            return new Error("Onboarding.Conflict", "They have already set their password and are in.");

        var found = await PersonAsync(onboarding.DealId, organizationId, userId, ct);
        if (found.IsFailure) return found.Error;
        var values = await ValuesAsync(organizationId, userId, onboarding.Name, onboarding.Email, found.Value.Company, found.Value.Deal.Name,
            onboarding.WelcomeMessage, onboarding.StartsOnUtc, onboarding.StartUndetermined, onboarding.Language, ct);

        var now = DateTime.UtcNow;
        onboarding.Status = OnboardingStatuses.Queued;
        onboarding.UpdatedAtUtc = now;
        AddStep(onboarding, "resent", now, null);
        await _onboarding.SaveAsync(ct);
        var queued = await QueueAsync(onboarding, found.Value, settings!, values, ct);
        return ToDto(onboarding, queued);
    }

    public async Task<Result<IReadOnlyList<OnboardingDto>>> ForDealAsync(Guid dealId, Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        // Only for a deal this person may see: a private deal's handoffs are as private.
        var deal = await _deals.GetByIdAsync(dealId, userId, organizationId, ct);
        if (deal.IsFailure) return deal.Error;
        return Result.Success(await ToDtosAsync(await _onboarding.ForDealAsync(dealId, organizationId, ct), ct));
    }

    public async Task<Result<OnboardingLanguageDto>> LanguageForDealAsync(Guid dealId, Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        var deal = await _deals.GetByIdAsync(dealId, userId, organizationId, ct);
        if (deal.IsFailure) return deal.Error;
        // As StartAsync reads it: the lead's, when the welcome is written in it, else the workspace's.
        var fromLead = Language(await _onboarding.LeadLanguageAsync(organizationId, dealId, null, ct));
        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        return new OnboardingLanguageDto(fromLead ?? settings?.DefaultLanguage ?? "fr", fromLead != null);
    }

    // ── Reports from the receiver ─────────────────────────────────────────────

    public async Task<Result<OnboardingReportReceipt>> ReportAsync(Guid id, string? token, OnboardingReportRequest request, CancellationToken ct = default)
    {
        // The same answer for a handoff that does not exist and a wrong token, so the
        // address tells a stranger nothing.
        var refused = new Error("General.Unauthorized", "That handoff and token do not match.");
        var found = await _onboarding.GetInAnyWorkspaceAsync(id, ct);
        if (found == null) return refused;
        using var acting = _tenant.ActFor(found.OrganizationId, found.CreatedByUserId);
        var settings = await _onboarding.GetSettingsAsync(found.OrganizationId, ct);
        if (string.IsNullOrWhiteSpace(settings?.WebhookSecret) || !WebhookSigning.IsCallbackToken(settings.WebhookSecret, id, token))
            return refused;

        var report = request.Event?.Trim().ToLowerInvariant() ?? "";
        if (!Reports.TryGetValue(report, out var reached))
            return new Error("Onboarding.Event", $"The event is one of {string.Join(", ", Reports.Keys)}.");
        var at = request.OccurredAtUtc is DateTime when && when > DateTime.UtcNow.AddDays(-30) && when < DateTime.UtcNow.AddMinutes(5)
            ? DateTime.SpecifyKind(when, DateTimeKind.Utc)
            : DateTime.UtcNow;
        var detail = Clip(Blank(request.Message), 300);

        // Two reports can land together (the account, then the email a moment later):
        // the one that loses the race reads the handoff again and applies itself on top.
        // A report the receiver sends again (its own retry) is taken, and changes nothing.
        var onboarding = found;
        var firstTime = false;
        for (var attempt = 0; ; attempt++)
        {
            var repeated = Since(onboarding, "queued", "resent").Any(s => s.Key == report);
            firstTime = !repeated;
            if (!repeated)
            {
                AddStep(onboarding, report, at, detail);
                onboarding.Status = Next(onboarding.Status, reached);
                if (Blank(request.AccountId) is { } account) onboarding.ExternalAccountId = Clip(account, 200);
                onboarding.UpdatedAtUtc = DateTime.UtcNow;
            }
            try
            {
                if (!repeated) await _onboarding.SaveAsync(ct);
                break;
            }
            catch (ConcurrencyConflictException) when (attempt < 3)
            {
                onboarding = await _onboarding.GetAsync(id, found.OrganizationId, ct);
                if (onboarding == null) return refused;
            }
        }

        if (firstTime)
        {
            var note = report switch
            {
                "email_sent" => ("Welcome & portal: welcome email sent", $"The portal sent {onboarding.Name} their welcome email, with the link to set a password."),
                "password_set" => ("Welcome & portal: they're in", $"{onboarding.Name} set their password and can sign in to the portal."),
                "email_failed" or "failed" => ("Welcome & portal: the portal reported a problem", detail ?? "The portal could not finish the welcome."),
                _ => ((string, string)?)null,
            };
            if (note is var (subject, body)) await NoteAsync(onboarding, subject, body, ct);
        }
        return new OnboardingReportReceipt(onboarding.Id, onboarding.Status);
    }

    // ── Pieces ────────────────────────────────────────────────────────────────

    private sealed record Person(DealDto Deal, Guid? ContactId, string Name, string Email, string? Phone, string? Company);

    /// <summary>The deal, if this person may see it, and the contact on it.</summary>
    private async Task<Result<Person>> PersonAsync(Guid dealId, Guid organizationId, Guid userId, CancellationToken ct)
    {
        var deal = await _deals.GetByIdAsync(dealId, userId, organizationId, ct);
        if (deal.IsFailure) return deal.Error;
        if (deal.Value.ContactId is not Guid contactId)
            return new Error("Onboarding.NoContact", "The deal has no contact to welcome. Add one to the deal first.");
        var contact = await _contacts.GetByIdAsync(contactId, userId, organizationId, ct);
        if (contact == null) return new Error("Onboarding.NoContact", "The deal's contact was not found.");
        return new Person(deal.Value, contact.Id, contact.Name.Trim(), contact.Email.Trim(), contact.Phone, deal.Value.CompanyName);
    }

    private async Task<OnboardingTemplate.Values> ValuesAsync(
        Guid organizationId, Guid userId, string name, string email, string? company, string? dealName,
        string? welcomeMessage, DateTime? startsOn, bool undetermined, string language, CancellationToken ct)
    {
        var sender = await _users.GetByIdAsync(userId, ct);
        var workspace = await _organizations.GetByIdAsync(organizationId, ct);
        return new OnboardingTemplate.Values(name, email, company, dealName, Blank(welcomeMessage),
            startsOn?.Date, startsOn == null, language, sender?.Name, workspace?.Name);
    }

    /// <summary>
    /// The person among the club's members here: the one linked to the deal's contact or lead
    /// (a countersigned membership contract may have admitted them already), else the one with
    /// their email, with the start brought up to date; else a new pending member.
    /// </summary>
    /// <param name="leadLanguage">The language set on the person's lead, which their club emails follow; null: the welcome's.</param>
    private async Task<Guid?> JoinClubAsync(DealOnboarding onboarding, Person person, Guid userId, string? leadLanguage, CancellationToken ct)
    {
        // The language on their lead (which may be one the welcome is not written in, such as
        // German), else the one the portal welcomes them in.
        var language = AppLanguages.Normalise(leadLanguage) ?? AppLanguages.Normalise(onboarding.Language);
        var member = await _onboarding.ClubMemberForAsync(onboarding.OrganizationId, onboarding.Email, onboarding.ContactId, onboarding.LeadId, ct);
        if (member == null)
        {
            // Made the way the club makes every member (ClubService): at its first tier on
            // sale, with the house account the money ledger keeps for each member, and links
            // to the contact and lead checked to be this workspace's. Active at once: a lead
            // converted with the welcome has agreed to join, contract or not, and the start is
            // set later, when the club fixes it. No dues and no fee: the club starts those when
            // the membership does.
            var space = onboarding.Name.IndexOf(' ');
            var first = space < 0 ? onboarding.Name : onboarding.Name[..space];
            var last = space < 0 ? "" : onboarding.Name[(space + 1)..].Trim();
            var joined = onboarding.StartsOnUtc ?? DateTime.UtcNow.Date;
            MemberWriteRequest Request(Guid? leadId) => new()
            {
                FirstName = Clip(first, 100),
                // A member has a last name; someone known by one name has it twice rather than none.
                LastName = Clip(last.Length > 0 ? last : first, 100),
                Email = onboarding.Email,
                Phone = onboarding.Phone,
                Status = "Active",
                JoinedAtUtc = joined,
                RenewsAtUtc = joined.AddYears(1),
                Notes = Clip($"Joined through the deal \"{person.Deal.Name}\".", 1000),
                ContactId = onboarding.ContactId,
                LeadId = leadId,
                StartsOnUtc = onboarding.StartsOnUtc,
                StartUndetermined = onboarding.StartUndetermined,
                // The club's statements and reminders to them follow it.
                PreferredLanguage = language,
            };
            var created = await _club.CreateMemberAsync(userId, onboarding.OrganizationId, Request(onboarding.LeadId), ct);
            // The lead came from the browser: one the club cannot link to is left off, not a reason to add nobody.
            if (created.IsFailure && onboarding.LeadId != null)
                created = await _club.CreateMemberAsync(userId, onboarding.OrganizationId, Request(null), ct);
            if (created.IsFailure)
            {
                // The handoff goes on without them: the portal welcome is what was asked for.
                _logger.LogWarning("Handoff {OnboardingId}: the club member could not be added: {Error}", onboarding.Id, created.Error.Description);
                return null;
            }
            member = await _onboarding.ClubMemberForAsync(onboarding.OrganizationId, onboarding.Email, onboarding.ContactId, onboarding.LeadId, ct);
            if (member == null) return created.Value.Id;
        }
        else
        {
            // Pending (added before, or by a contract not signed yet) becomes Active with the
            // welcome; a lapsed or cancelled member is the club's to reinstate.
            if (member.Status == "Pending") member.Status = "Active";
            member.StartsOnUtc = onboarding.StartsOnUtc;
            member.StartUndetermined = onboarding.StartUndetermined;
            member.ContactId ??= onboarding.ContactId;
            // A member the club already had keeps the language staff set; one with none takes the lead's or the handoff's.
            member.PreferredLanguage ??= language;
        }
        member.DealId ??= onboarding.DealId;
        return member.Id;
    }

    /// <summary>
    /// The tags and custom field values of the lead being converted, carried onto its club member
    /// (ILeadToMemberCopy). A copy that fails is logged: the handoff, which is what was asked for, goes on.
    /// </summary>
    private async Task CopyLeadDetailsAsync(DealOnboarding onboarding, Guid memberId, Guid userId)
    {
        if (_leadCopy == null) return;
        try
        {
            // Not the request's token: the member is made, and a client that hangs up must not stop the copy half way.
            await _leadCopy.CopyAsync(onboarding.OrganizationId, memberId, onboarding.LeadId, userId, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Handoff {OnboardingId}: the lead's tags and fields could not be copied to the member", onboarding.Id);
        }
    }

    /// <summary>Queue the handoff for the outbox, which posts it, signed, and retries until it is taken.</summary>
    private async Task<OutboundMessage?> QueueAsync(DealOnboarding onboarding, Person person, OnboardingSettings settings, OnboardingTemplate.Values values, CancellationToken ct)
    {
        var sender = Sender(settings, await _organizations.GetByIdAsync(onboarding.OrganizationId, ct));
        var space = onboarding.Name.IndexOf(' ');
        // Who referred them, so the portal credits that member: read at each sending, so a referrer
        // set since the first handoff goes with a resend.
        var referrer = await _onboarding.ReferrerOfAsync(onboarding.OrganizationId, onboarding.DealId, onboarding.LeadId, onboarding.ClubMemberId, ct);
        var payload = new
        {
            version = 1,
            onboardingId = onboarding.Id,
            deal = new { id = person.Deal.Id, name = person.Deal.Name, amount = person.Deal.Amount, currency = person.Deal.Currency, stage = person.Deal.DealStageName ?? person.Deal.Stage },
            contact = new
            {
                id = onboarding.ContactId,
                name = onboarding.Name,
                firstName = space < 0 ? onboarding.Name : onboarding.Name[..space],
                lastName = space < 0 ? "" : onboarding.Name[(space + 1)..].Trim(),
                email = onboarding.Email,
                phone = onboarding.Phone,
                company = person.Company,
            },
            membership = new
            {
                startsOn = onboarding.StartsOnUtc?.ToString("yyyy-MM-dd"),
                startUndetermined = onboarding.StartUndetermined,
                clubMemberId = onboarding.ClubMemberId,
            },
            language = onboarding.Language,
            welcomeMessage = onboarding.WelcomeMessage,
            email = onboarding.EmailHtml == null && onboarding.EmailSubject == null
                ? null
                : new { subject = onboarding.EmailSubject, html = onboarding.EmailHtml },
            callback = new
            {
                url = CallbackUrl(onboarding.Id),
                token = WebhookSigning.CallbackToken(settings.WebhookSecret!, onboarding.Id),
            },
            referrer = referrer is { } by ? new { name = by.Name, email = by.Email } : null,
            sentBy = new { name = values.SenderName },
            // Who the email is from: the organization, by name, with its replies coming
            // back to it. The portal sends from this address only on a domain its mail
            // service may send for, and otherwise from its own, replying here.
            from = new { name = sender.Name, email = sender.Email, replyTo = sender.ReplyTo },
            workspace = new { id = onboarding.OrganizationId, name = values.Workspace },
        };
        var now = DateTime.UtcNow;
        var message = new OutboundMessage
        {
            Id = Guid.NewGuid(),
            OrganizationId = onboarding.OrganizationId,
            Channel = OutboundChannels.Webhook,
            Source = OutboundSources.Onboarding,
            SourceId = onboarding.Id,
            Status = OutboundStatuses.Queued,
            NextAttemptAtUtc = now,
            CreatedAtUtc = now,
            CreatedByUserId = onboarding.CreatedByUserId,
            EventName = HandoffEvent,
            PayloadJson = JsonSerializer.Serialize(payload, Json),
            DealId = onboarding.DealId,
            ContactId = onboarding.ContactId,
        };
        try
        {
            // Not the request's token: the handoff is saved, and a person who closes the
            // page now must not leave it without its message.
            await _outbox.AddAsync(message, CancellationToken.None);
            onboarding.OutboundMessageId = message.Id;
            await _onboarding.SaveAsync(CancellationToken.None);
            _signal.Notify();
            return message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The handoff stays, shown as not handed over, and Resend tries again.
            _logger.LogError(ex, "Handoff {OnboardingId} could not be queued", onboarding.Id);
            return null;
        }
    }

    private async Task NoteAsync(DealOnboarding onboarding, string subject, string body, CancellationToken ct)
    {
        try
        {
            var created = await _activities.CreateAsync(onboarding.CreatedByUserId, onboarding.OrganizationId, new CreateActivityRequest
            {
                Type = "system",
                Subject = subject,
                Body = body,
                DealId = onboarding.DealId,
                ContactId = onboarding.ContactId,
                IsAutomated = true,
            }, ct);
            if (created.IsFailure)
                _logger.LogWarning("Handoff {OnboardingId}: its timeline entry was refused: {Error}", onboarding.Id, created.Error.Description);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The timeline is a record of it, not the handoff itself.
            _logger.LogWarning(ex, "Handoff {OnboardingId}: its timeline entry could not be written", onboarding.Id);
        }
    }

    internal static Dictionary<string, string> Headers(string eventName, Guid id, string secret, string body)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new Dictionary<string, string>
        {
            ["X-Cadence-Event"] = eventName,
            ["X-Cadence-Event-Id"] = id.ToString("D"),
            [WebhookSigning.TimestampHeader] = timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [WebhookSigning.SignatureHeader] = WebhookSigning.Sign(secret, timestamp, body),
        };
    }

    // ── Steps and status ──────────────────────────────────────────────────────

    private static readonly string[] Order =
    {
        OnboardingStatuses.Queued, OnboardingStatuses.Delivered, OnboardingStatuses.AccountReady, OnboardingStatuses.Welcomed, OnboardingStatuses.Active,
    };

    /// <summary>
    /// Where a report leaves the handoff: forward, never back (an account report arriving
    /// after the email's leaves it welcomed), and a failure only until they are in.
    /// Any progress after a failure clears it, as after a resend that worked.
    /// </summary>
    internal static string Next(string current, string reached)
    {
        if (reached == OnboardingStatuses.Failed)
            return current == OnboardingStatuses.Active ? current : OnboardingStatuses.Failed;
        if (current == OnboardingStatuses.Failed) return reached;
        return Array.IndexOf(Order, reached) > Array.IndexOf(Order, current) ? reached : current;
    }

    private static List<OnboardingStepDto> Steps(DealOnboarding onboarding)
    {
        try
        {
            return JsonSerializer.Deserialize<List<OnboardingStepDto>>(onboarding.StepsJson, Json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    /// <summary>The steps since the latest of <paramref name="marks"/>: this round of handing over.</summary>
    private static List<OnboardingStepDto> Since(DealOnboarding onboarding, params string[] marks)
    {
        var steps = Steps(onboarding);
        var from = steps.FindLastIndex(s => marks.Contains(s.Key));
        return from < 0 ? steps : steps.Skip(from + 1).ToList();
    }

    private static void AddStep(DealOnboarding onboarding, string key, DateTime at, string? detail)
    {
        var steps = Steps(onboarding);
        steps.Add(new OnboardingStepDto(key, at, detail));
        // The first step says when it began; past the cap, the oldest after it go.
        if (steps.Count > MaxSteps) steps.RemoveRange(1, steps.Count - MaxSteps);
        onboarding.StepsJson = JsonSerializer.Serialize(steps, Json);
    }

    private static IReadOnlyCollection<Guid> Ids(params DealOnboarding[] rows) =>
        rows.Where(o => o.OutboundMessageId != null).Select(o => o.OutboundMessageId!.Value).ToList();

    private async Task<IReadOnlyList<OnboardingDto>> ToDtosAsync(IReadOnlyList<DealOnboarding> rows, CancellationToken ct)
    {
        var messages = await _onboarding.MessagesAsync(Ids(rows.ToArray()), ct);
        return rows.Select(o => ToDto(o, o.OutboundMessageId is Guid id ? messages.GetValueOrDefault(id) : null)).ToList();
    }

    /// <summary>
    /// The handoff as it stands, with what the outbox knows folded in: taken by the
    /// receiver, or given up on, before the receiver has reported anything.
    /// </summary>
    internal static OnboardingDto ToDto(DealOnboarding o, OutboundMessage? message)
    {
        var steps = Steps(o);
        var status = o.Status;
        if (message?.Status == OutboundStatuses.Sent && message.SentAtUtc is DateTime sent)
        {
            // Shown in its place, after the latest send it belongs to.
            var round = steps.FindLastIndex(s => s.Key is "queued" or "resent");
            if (!steps.Skip(round + 1).Any(s => s.Key == "delivered"))
            {
                steps.Insert(round + 1, new OnboardingStepDto("delivered", sent, null));
            }
            if (status == OnboardingStatuses.Queued) status = OnboardingStatuses.Delivered;
        }
        else if (status == OnboardingStatuses.Queued && (message == null || message.Status is OutboundStatuses.Failed or OutboundStatuses.Cancelled))
        {
            status = OnboardingStatuses.Failed;
            steps.Add(new OnboardingStepDto("undeliverable", o.UpdatedAtUtc,
                message?.LastError ?? "It could not be queued for the portal."));
        }
        var delivery = message == null ? null : new OnboardingDeliveryDto(
            message.Status, message.Attempts, message.LastStatusCode, message.LastError, message.SentAtUtc,
            message.Status == OutboundStatuses.Queued ? message.NextAttemptAtUtc : null);
        var canResend = status != OnboardingStatuses.Active && message?.Status != OutboundStatuses.Queued;
        return new OnboardingDto(o.Id, o.DealId, o.LeadId, o.ContactId, o.ClubMemberId, o.Name, o.Email, o.Language, o.WelcomeMessage,
            o.StartsOnUtc, o.StartUndetermined, status, steps, delivery, o.ExternalAccountId, canResend, o.CreatedAtUtc, o.UpdatedAtUtc);
    }

    private sealed record SenderInfo(string? Name, string? Email, string? ReplyTo);

    /// <summary>Who the welcome is from: what the workspace set, or the organization's name and its own sending address.</summary>
    private static SenderInfo Sender(OnboardingSettings? s, Organization? workspace) => new(
        Blank(s?.SenderName) ?? Blank(workspace?.Name),
        Blank(s?.SenderEmail),
        Blank(s?.ReplyTo) ?? (Blank(workspace?.SendingAddress) is { } own && IsEmail(own) ? own : null));

    private static OnboardingSettingsDto ToDto(OnboardingSettings? s, Organization? workspace)
    {
        var language = s?.DefaultLanguage ?? "fr";
        var emails = (s?.Emails ?? new List<OnboardingEmailVersion>())
            .OrderBy(v => v.Language == language ? 0 : 1).ThenBy(v => v.Language, StringComparer.Ordinal)
            .Select(v => new OnboardingEmailDto(v.Language, v.Subject, v.Html))
            .ToList();
        // EmailSubject and EmailHtml: the default language's, for a client that knows only one email.
        var standing = emails.FirstOrDefault(e => e.Language == language);
        return new OnboardingSettingsDto(
            s?.WebhookUrl,
            !string.IsNullOrWhiteSpace(s?.WebhookSecret),
            string.IsNullOrWhiteSpace(s?.WebhookSecret) ? null : s!.WebhookSecret![^4..],
            s?.Enabled ?? true,
            standing?.Subject,
            standing?.Html,
            language,
            s?.AddToClubMembers ?? true,
            NotSetUp(s) == null,
            s?.UpdatedAtUtc,
            OnboardingTemplate.CadenceFields,
            OnboardingTemplate.ReceiverFields,
            s?.SenderName,
            s?.SenderEmail,
            s?.ReplyTo,
            Blank(workspace?.Name),
            Blank(workspace?.SendingAddress) is { } own && IsEmail(own) ? own : null,
            s?.BookingPageUrl,
            emails);
    }

    // ── Rules ─────────────────────────────────────────────────────────────────

    private static Error? NotSetUp(OnboardingSettings? s) =>
        string.IsNullOrWhiteSpace(s?.WebhookUrl) || string.IsNullOrWhiteSpace(s.WebhookSecret)
            ? new Error("Onboarding.NotSetUp", "Set up Welcome & portal in Settings first: the portal's address and its signing secret.")
            : null;

    /// <summary>
    /// Why this cannot be the meeting booking page, or null: an https page on the internet, which
    /// a lead opens from their newsletter with their invitation added to it.
    /// </summary>
    internal static string? BookingPageProblem(string url) =>
        url.Length > 500 ? "The booking page's address can be at most 500 characters."
        : !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host)
            ? "The booking page must be an https address, such as https://pavillon46.ch/rendez-vous."
            : !PublicAddress.LooksPublic(uri)
                ? "The booking page must be on the public internet: leads open it from their email."
                : null;

    /// <summary>Why the address cannot be posted to, or null. Checked again on the address dialled.</summary>
    private static string? AddressProblem(string url) =>
        !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            ? "The portal's address must be an https URL."
            : !PublicAddress.LooksPublic(uri)
                ? "The portal's address must be on the public internet."
                : null;

    /// <summary>Why this cannot be a welcome email the workspace keeps, or null.</summary>
    private static Error? EmailProblem(string? subject, string? html)
    {
        if ((subject?.Trim().Length ?? 0) > MaxSubject) return new Error("Onboarding.TooLong", $"The subject can be at most {MaxSubject} characters.");
        if ((html?.Length ?? 0) > MaxHtml) return new Error("Onboarding.TooLong", $"The email's HTML can be at most {MaxHtml / 1000} KB.");
        return UnknownPlaceholders(subject, html) is { Count: > 0 } unknown ? Unknown(unknown) : null;
    }

    private static Error? Problem(string? message, string? subject, string? html, DateTime? startsOn)
    {
        if ((message?.Length ?? 0) > MaxMessage) return new Error("Onboarding.TooLong", $"The welcome message can be at most {MaxMessage} characters.");
        if ((subject?.Trim().Length ?? 0) > MaxSubject) return new Error("Onboarding.TooLong", $"The subject can be at most {MaxSubject} characters.");
        if ((html?.Length ?? 0) > MaxHtml) return new Error("Onboarding.TooLong", $"The email's HTML can be at most {MaxHtml / 1000} KB.");
        if (startsOn is DateTime d && (d.Year < 2000 || d.Year > 2100)) return new Error("Onboarding.StartDate", "That start date is not a real one.");
        return null;
    }

    private static List<string> UnknownPlaceholders(string? subject, string? html)
    {
        var sample = new OnboardingTemplate.Values("A B", "a@b.c", null, null, null, null, true, "en", null, null);
        OnboardingTemplate.Fill(subject, sample, html: false, out var a);
        OnboardingTemplate.Fill(html, sample, html: true, out var b);
        return a.Concat(b).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Error Unknown(IReadOnlyList<string> unknown) => new("Onboarding.Unfilled",
        $"Nothing fills {string.Join(", ", unknown)}. Use one of the listed placeholders, or give it a fallback, like {{{{name|there}}}}.");

    private static string? Language(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        "fr" => "fr",
        "en" => "en",
        _ => null,
    };

    private static string LanguageName(string language) => language == "fr" ? "French" : "English";

    /// <summary>
    /// The workspace's welcome email for a handoff in <paramref name="language"/>: the one written
    /// in it. Null when the workspace has written none at all, and the receiver sends its own
    /// design. A workspace that wrote one in another language only is never answered with that
    /// one: someone who chose English does not get the French letter (see <see cref="MissingLanguageError"/>).
    /// </summary>
    internal static OnboardingEmailVersion? WelcomeEmailFor(OnboardingSettings? settings, string language) =>
        settings?.Emails.FirstOrDefault(v => v.Language == language && Written(v));

    private static bool Written(OnboardingEmailVersion v) => !string.IsNullOrWhiteSpace(v.Subject) || !string.IsNullOrWhiteSpace(v.Html);

    /// <summary>
    /// Why a welcome in <paramref name="language"/> cannot go: the workspace wrote its welcome email
    /// in another language but not in this one, and no email of the handoff's own was given. Null
    /// when it can go: written in this language, written in none (the receiver's design), or given.
    /// </summary>
    internal static Error? MissingLanguageError(OnboardingSettings? settings, string language, string? ownHtml)
    {
        if (!string.IsNullOrWhiteSpace(ownHtml) || settings == null) return null;
        var written = settings.Emails.Where(Written).Select(v => v.Language).Distinct().ToList();
        if (written.Count == 0 || written.Contains(language)) return null;
        var other = written.Contains(settings.DefaultLanguage) ? settings.DefaultLanguage : written[0];
        return new Error("Onboarding.NoWelcomeInLanguage",
            $"There is no {LanguageName(language)} welcome email yet, so this welcome cannot go in {LanguageName(language)}. "
            + $"Write it in Settings › Welcome & portal, or send this welcome in {LanguageName(other)}.");
    }

    private static string DefaultSubject(string language, string? workspace) => language == "fr"
        ? $"Bienvenue{(string.IsNullOrWhiteSpace(workspace) ? "" : " chez " + workspace)}, {{{{firstName}}}}"
        : $"Welcome{(string.IsNullOrWhiteSpace(workspace) ? "" : " to " + workspace)}, {{{{firstName}}}}";

    /// <summary>
    /// What the receiver's own design will say, roughly: the preview when the workspace
    /// has no HTML of its own.
    /// </summary>
    private static string StandIn(OnboardingTemplate.Values v, string language)
    {
        var fr = language == "fr";
        static string E(string? s) => OnboardingTemplate.Html(s);
        var first = v.Name.Split(' ', 2)[0];
        var message = string.IsNullOrWhiteSpace(v.WelcomeMessage) ? "" :
            $"<p style=\"margin:0 0 16px;padding:14px 16px;border-left:3px solid #f97316;background:#fff7ed;border-radius:8px;color:#334155\">{E(v.WelcomeMessage).Replace("\n", "<br>")}</p>";
        return $"""
            <div style="font-family:Georgia,serif;max-width:560px;margin:0 auto;padding:32px 28px;background:#ffffff;color:#0f172a">
              <p style="margin:0 0 6px;font:600 12px/1.4 system-ui,sans-serif;letter-spacing:.12em;text-transform:uppercase;color:#94a3b8">{E(v.Workspace)}</p>
              <h1 style="margin:0 0 18px;font-size:26px;font-weight:normal">{(fr ? "Bienvenue" : "Welcome")}, {E(first)}</h1>
              {message}
              <p style="margin:0 0 16px;font:15px/1.6 system-ui,sans-serif;color:#334155">{(fr ? "Votre espace membre est prêt. Choisissez votre mot de passe pour vous connecter avec" : "Your member area is ready. Choose your password to sign in with")} <strong>{E(v.Email)}</strong>.</p>
              <p style="margin:0 0 22px;font:15px/1.6 system-ui,sans-serif;color:#334155">{(fr ? "Début de votre adhésion" : "Your membership starts")}: <strong>{E(OnboardingTemplate.StartDate(v.StartsOn, v.StartUndetermined, language))}</strong></p>
              <p style="margin:0"><a href="#set-password" style="display:inline-block;padding:12px 22px;border-radius:999px;background:#0f172a;color:#ffffff;text-decoration:none;font:600 14px system-ui,sans-serif">{(fr ? "Choisir mon mot de passe" : "Set my password")}</a></p>
            </div>
            """;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>One plain address: no name, no list, no line breaks, a dot in the domain.</summary>
    private static bool IsEmail(string value)
    {
        var v = value.Trim();
        if (v.Length > 256 || v.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is ',' or ';' or '<' or '>')) return false;
        var at = v.IndexOf('@');
        return at > 0 && at == v.LastIndexOf('@') && v.IndexOf('.', at) > at + 1 && !v.EndsWith('.');
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Blank(v.GetString()) : null;

    private static string? Clip(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];
}
