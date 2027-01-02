using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.Configuration;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ACI.Application.Services;

/// <summary>
/// An email for the outbox: who it is for, the words with their placeholders, and who
/// is behind it. The outbox fills the placeholders, checks the suppression list and
/// decides who it is from and where replies go.
/// </summary>
public sealed record OutboundEmailRequest
{
    public required Guid OrganizationId { get; init; }

    /// <summary><see cref="OutboundSources"/>.</summary>
    public required string Source { get; init; }

    /// <summary>The enrollment, rule or campaign behind it.</summary>
    public Guid? SourceId { get; init; }

    public required IReadOnlyList<string> To { get; init; }
    public IReadOnlyList<string> Cc { get; init; } = [];
    public IReadOnlyList<string> Bcc { get; init; } = [];

    /// <summary>The recipient's name, when the message has no lead or contact to take it from.</summary>
    public string? RecipientName { get; init; }

    /// <summary>The language it is written in ("fr", "en"), so its footer is in it too; English when none.</summary>
    public string? Language { get; init; }

    /// <summary>The subject as written; placeholders are filled.</summary>
    public required string Subject { get; init; }

    /// <summary>The words as written, plain text; placeholders are filled and the footer added.</summary>
    public required string Body { get; init; }

    /// <summary>
    /// A finished HTML part, in place of the one made from <see cref="Body"/>, its placeholders
    /// already filled (and HTML-encoded) for the one person it is for. Taken for a test copy of
    /// a designed email (<see cref="ForOwnTeam"/>), sent as it is, and for a designed email to
    /// one lead (a newsletter), which gets the same unsubscribe footer as any other at the foot
    /// of its HTML, and the List-Unsubscribe headers. <see cref="Body"/> is its plain-text part.
    /// </summary>
    public string? Html { get; init; }

    /// <summary>
    /// The email's design (<see cref="EmailLayout"/>), drawn for the person it is for once its
    /// placeholders are filled: given the filled subject and body and the name it goes out under,
    /// it answers the design, which becomes the HTML part and the plain-text part. The footer
    /// (the unsubscribe link, where the email carries one) is added to both as to any other email,
    /// and everything from a record is escaped by the design. Null: <see cref="Body"/> is the
    /// plain-text part and the HTML part is made from it. Not with <see cref="Html"/>.
    /// </summary>
    public Func<EmailDraft, EmailDesign>? Design { get; init; }

    /// <summary>
    /// Not sent before this: a newsletter to many leads is spread over minutes, so the mail
    /// server takes it at a steady rate rather than all at once. Null: as soon as it can go.
    /// </summary>
    public DateTime? NotBeforeUtc { get; init; }

    /// <summary>Who queued it: the timeline entry is theirs, and they hear about a message that fails.</summary>
    public Guid? CreatedByUserId { get; init; }

    /// <summary>
    /// The person behind the email, while they are in the workspace (else its owner): they fill
    /// {{senderName}}. Replies go to their address only when the workspace has none of its own.
    /// </summary>
    public Guid? ReplyToUserId { get; init; }

    public Guid? LeadId { get; init; }
    public Guid? ContactId { get; init; }
    public Guid? DealId { get; init; }
    public Guid? MemberId { get; init; }

    /// <summary>
    /// For an email to a club member (<see cref="MemberId"/>, one address): marketing, which
    /// needs the member's consent to marketing by email and carries a link that withdraws it,
    /// or service (a statement, a booking), which goes whatever they said. Null for sales
    /// outreach, as before.
    /// </summary>
    public string? Purpose { get; init; }

    /// <summary>
    /// For someone in the workspace itself, such as a campaign's test copy for the person who
    /// pressed "Send a test to me", or a test copy they send to an address of their choosing:
    /// nobody is unsubscribing from a test, so it carries no unsubscribe link.
    /// </summary>
    public bool ForOwnTeam { get; init; }

    /// <summary>A person wrote it, so its timeline entry is their response (see <see cref="OutboundMessage.CountsAsResponse"/>).</summary>
    public bool CountsAsResponse { get; init; }

    /// <summary>Put the lead's open-tracking image in the HTML part, where it can work.</summary>
    public bool TrackOpens { get; init; }

    /// <summary>
    /// A person is waiting for the answer: the first attempt is made at once with
    /// <see cref="IOutbox.SendNowAsync"/>, which holds the message meanwhile, and a
    /// placeholder that cannot be filled is refused rather than left out.
    /// </summary>
    public bool PersonWaiting { get; init; }

    /// <summary>
    /// Files that go with it (a statement's PDF), kept with the message so every attempt
    /// sends the same ones.
    /// </summary>
    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// The name it is from, when not the workspace's: the member portal's invitations and
    /// sign-in links go under the sender name set in Welcome &amp; portal.
    /// </summary>
    public string? FromName { get; init; }

    /// <summary>
    /// The address it is from, when not the workspace's own. Used only on a domain the mail
    /// service has verified for this workspace, as its own sending address is; any other is
    /// left out, and the email goes from the usual address under <see cref="FromName"/>.
    /// </summary>
    public string? FromAddress { get; init; }

    /// <summary>Where replies go, when not to the workspace's own address.</summary>
    public string? ReplyTo { get; init; }
}

/// <summary>What the outbox hands an email's design: its words with the placeholders filled for the one person it is for.</summary>
/// <param name="WorkspaceName">The name it goes out under, which a club's design shows at its head.</param>
public sealed record EmailDraft(string Subject, string Body, string? WorkspaceName);

/// <summary>
/// An email from the platform itself to the people who run it (a platform admin), such as the
/// daily site analytics: it belongs to no workspace, goes from the configured sender address
/// under its name (Email:FromName), carries no unsubscribe link and no reply address, and no
/// workspace's suppression list, timeline or bell is involved.
/// </summary>
public sealed record PlatformEmailRequest
{
    /// <summary><see cref="OutboundSources"/>.</summary>
    public required string Source { get; init; }

    /// <summary>The one address it goes to.</summary>
    public required string To { get; init; }

    /// <summary>The subject as it goes; nothing is filled in.</summary>
    public required string Subject { get; init; }

    /// <summary>The plain-text part as it goes; nothing is filled in.</summary>
    public required string Body { get; init; }

    /// <summary>A finished HTML part; null: one made from <see cref="Body"/>.</summary>
    public string? Html { get; init; }
}

/// <summary>How an attempt at a message ended.</summary>
public enum OutboxAttemptResult
{
    /// <summary>It went.</summary>
    Sent,
    /// <summary>It did not go this time and is queued for another attempt.</summary>
    Queued,
    /// <summary>No mail server is set up. Nothing was attempted, and it will not be sent later.</summary>
    NotConfigured,
    /// <summary>It was refused for good, or still failing after the last attempt. It will not be sent.</summary>
    Failed,
    /// <summary>Someone it was for had asked not to be emailed, or their address had bounced. It was not sent.</summary>
    Suppressed,
}

/// <param name="Error">Why it did not go, fit to show the person who sent it.</param>
/// <param name="Code">For a suppressed message, the error code of the refusal (Contact.DoNotContact, Email.Suppressed).</param>
public sealed record OutboxAttempt(OutboxAttemptResult Result, string? Error = null, string? Code = null);

public interface IOutbox
{
    /// <summary>
    /// Queues an email: fills its placeholders, refuses anyone on the suppression list
    /// (do not contact, unsubscribed, bounced, complained), and settles who it is from,
    /// where replies go and its Message-ID. Nothing is sent here.
    /// </summary>
    Task<Result<OutboundMessage>> QueueEmailAsync(OutboundEmailRequest request, CancellationToken ct = default);

    /// <summary>
    /// Queues an email from the platform to one of the people who run it
    /// (<see cref="PlatformEmailRequest"/>). It has no workspace: the dispatcher sends it like
    /// any other, without a workspace's checks.
    /// </summary>
    Task<Result<OutboundMessage>> QueuePlatformEmailAsync(PlatformEmailRequest request, CancellationToken ct = default);

    /// <summary>
    /// The first attempt at a message queued with <see cref="OutboundEmailRequest.PersonWaiting"/>,
    /// made while the person waits. When it does not go but may later, it stays queued.
    /// </summary>
    Task<OutboxAttempt> SendNowAsync(OutboundMessage message, CancellationToken ct = default);

    /// <summary>One due message, claimed and attempted: what the dispatcher runs for each.</summary>
    Task ProcessAsync(DueOutboundMessage due, CancellationToken ct = default);

    /// <summary>Takes back an email still waiting to be sent: by whoever queued it, or a manager.</summary>
    Task<Result> CancelAsync(Guid id, Guid organizationId, Guid userId, CancellationToken ct = default);

    /// <summary>The workspace's latest webhook deliveries, for its owner and managers.</summary>
    Task<Result<IReadOnlyList<WebhookDeliveryDto>>> WebhookDeliveriesAsync(Guid organizationId, Guid userId, CancellationToken ct = default);

    /// <summary>Whether something queued for this sender record (a sequence enrollment) has still not gone.</summary>
    Task<bool> HasQueuedAsync(Guid sourceId, CancellationToken ct = default);

    /// <summary>
    /// Why an email to these addresses would be refused (do not contact, unsubscribed, bounced, no
    /// consent to marketing); null when it would be queued.
    /// </summary>
    Task<Error?> RefusalAsync(Guid organizationId, IReadOnlyList<string> addresses, Guid? leadId, Guid? contactId, string? purpose, Guid? memberId, CancellationToken ct = default);
}

/// <summary>
/// One outbox for everything a workspace sends: composer and assistant email, sequence
/// steps, automation email and the outbound webhook.
/// </summary>
/// <remarks>
/// <para>
/// Each of those used to send in its own way. Automation email and webhooks went out
/// inside the request that saved a lead, so a slow mail server or receiver held that
/// save up, and a failure was logged and lost. Sequences retried, the others did not.
/// Do not contact was honoured in some places, merge fields filled in others, and
/// only some sends reached the record's timeline.
/// </para>
/// <para>
/// Now every message is a row in OutboundMessages. It is checked against the
/// suppression list when it is queued and again when it goes, sent by a background
/// dispatcher that retries with growing gaps (a minute, five, fifteen, then hours, for
/// about two days), and written once on the record's timeline when it has gone. It
/// carries its own Message-ID and, when replies are captured, a reply address of its
/// own, so a reply or a bounce can be traced back to it.
/// </para>
/// <para>
/// Delivery is at least once: an instance that dies between handing a message to the
/// mail server and recording it leaves it to be sent again when its claim runs out.
/// </para>
/// </remarks>
public sealed class OutboxService : IOutbox, IOutboundWebhookPublisher
{
    /// <summary>How long one attempt holds a message before another instance may take it.</summary>
    internal static readonly TimeSpan ClaimFor = TimeSpan.FromMinutes(5);

    /// <summary>The wait after each failed attempt: about two days in all.</summary>
    internal static readonly TimeSpan[] RetryDelays =
    {
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1),
        TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromHours(24),
    };

    /// <summary>The first attempt and one after each retry delay.</summary>
    public static readonly int MaxAttempts = RetryDelays.Length + 1;

    /// <summary>OutboundMessages.FromName is nvarchar(200).</summary>
    internal const int MaxFromName = 200;

    private readonly IOutboxRepository _messages;
    private readonly IEmailSender _email;
    private readonly IWebhookTransport _webhooks;
    private readonly IOutreachMail _outreach;
    private readonly IContactRepository _contacts;
    private readonly ISequenceRepository _targets;
    private readonly IOrganizationRepository _organizations;
    private readonly IActivityService _activities;
    private readonly INotificationService _notifications;
    private readonly IOutboxSignal _signal;
    private readonly EmailSettings _settings;
    private readonly ILogger<OutboxService> _logger;
    private readonly ITenantContext? _tenant;
    private readonly IMemberMailRules? _members;
    private readonly IOnboardingRepository? _onboarding;
    private readonly ICampaignRepository? _campaigns;

    public OutboxService(
        IOutboxRepository messages,
        IEmailSender email,
        IWebhookTransport webhooks,
        IOutreachMail outreach,
        IContactRepository contacts,
        ISequenceRepository targets,
        IOrganizationRepository organizations,
        IActivityService activities,
        INotificationService notifications,
        IOutboxSignal signal,
        IOptions<EmailSettings> settings,
        ILogger<OutboxService> logger,
        ITenantContext? tenant = null,
        IMemberMailRules? members = null,
        IOnboardingRepository? onboarding = null,
        ICampaignRepository? campaigns = null)
    {
        _messages = messages;
        _email = email;
        _webhooks = webhooks;
        _outreach = outreach;
        _contacts = contacts;
        _targets = targets;
        _organizations = organizations;
        _activities = activities;
        _notifications = notifications;
        _signal = signal;
        _settings = settings.Value;
        _logger = logger;
        _tenant = tenant;
        _members = members;
        _onboarding = onboarding;
        _campaigns = campaigns;
    }

    // ── Queueing ──────────────────────────────────────────────────────────────

    public async Task<Result<OutboundMessage>> QueueEmailAsync(OutboundEmailRequest request, CancellationToken ct = default)
    {
        var to = Addresses(request.To);
        var cc = Addresses(request.Cc);
        var bcc = Addresses(request.Bcc);
        if (to.Count == 0) return new Error("Email.NoRecipient", "Add at least one recipient.");
        var wrong = to.Concat(cc).Concat(bcc).FirstOrDefault(a => !ValidationHelper.IsValidEmail(a));
        if (wrong != null) return new Error("Email.InvalidAddress", $"\"{wrong}\" is not a valid email address.");

        var purpose = request.Purpose;
        if (purpose != null)
        {
            // A member's consent and their unsubscribe link are theirs alone, so an email
            // with a purpose goes to one member and nobody else.
            if (!ConsentPurposes.All.Contains(purpose))
                return new Error("Email.PurposeInvalid", "An email to a member is for marketing or a service message.");
            if (request.MemberId == null || to.Count != 1 || cc.Count > 0 || bcc.Count > 0)
                return new Error("Email.PurposeNeedsMember", "An email to a member goes to that member's address alone.");
        }

        // A finished HTML part goes as it is in a test copy alone. Anything else with HTML of its
        // own is a designed email to one lead, which gets the unsubscribe footer in its HTML as
        // every email does: the link is that one person's, so it goes to nobody else.
        if (request.Html != null && !request.ForOwnTeam
            && (request.LeadId == null || purpose != null || request.MemberId != null || to.Count != 1 || cc.Count > 0 || bcc.Count > 0))
            return new Error("Email.HtmlForTestsOnly", "Only a test copy, or an email to one lead, is sent with HTML of its own.");
        if (request.Html != null && request.Design != null)
            return new Error("Email.HtmlAndDesign", "An email is sent with HTML of its own or with a design, not both.");

        var organizationId = request.OrganizationId;
        if (await RefusalAsync(organizationId, to.Concat(cc).Concat(bcc).ToList(), request.LeadId, request.ContactId, purpose, request.MemberId, ct) is { } refusal)
            return refusal;

        // Under the workspace's name, from its own address once that is verified, and a
        // reply goes to that address too (info@), never to one team member's own inbox.
        var sender = await _outreach.SenderAsync(organizationId, request.ReplyToUserId, ct);
        var values = await MergeValuesAsync(request, to, sender, ct);
        var subject = OneLine(MergeFields.Fill(request.Subject, values, out var subjectUnfilled));
        var body = MergeFields.Fill(request.Body, values, out var bodyUnfilled);
        if (request.PersonWaiting)
        {
            var unfilled = subjectUnfilled.Concat(bodyUnfilled).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (unfilled.Count > 0) return UnfilledError(unfilled);
        }
        if (subject.Length == 0) return new Error("Email.NoSubject", "Add a subject.");
        if (subject.Length > 300) subject = subject[..300];

        // A designed email is drawn here, from its words as filled for this person: the design
        // is both parts, and the footer below goes on them as on any other email.
        var text = body;
        var html = request.Html;
        if (request.Design != null)
        {
            var drawn = EmailLayout.Render(request.Design(new EmailDraft(subject, body, sender.WorkspaceName)), subject);
            (html, text) = (drawn.Html, drawn.Text.TrimEnd());
        }

        // A link at the foot for each person it is visibly addressed to, to stop this
        // workspace's email. Not for Bcc: naming them would show everyone who else got it.
        // A member's marketing carries a link that withdraws their consent to it, and a
        // service message none: their choices do not stop their statements.
        var tracking = request.TrackOpens && request.LeadId is Guid leadId ? _outreach.TrackingUrl(leadId) : null;
        var mail = request.ForOwnTeam
            ? new OutreachBody(text, html ?? PlainTextEmail.ToHtml(text, null, sender.WorkspaceName), null)
            : purpose != null && request.MemberId is Guid memberId
                ? _outreach.MemberBody(organizationId, sender.WorkspaceName, text, memberId, to[0], purpose == ConsentPurposes.Marketing,
                    purpose == ConsentPurposes.Marketing ? await MemberLanguageAsync(organizationId, memberId, ct) : AppLanguages.English, html)
                : _outreach.Body(organizationId, sender.WorkspaceName, text, to.Concat(cc).ToList(), tracking, request.Language, html);
        // A designed email to a lead goes with its unsubscribe link or not at all: without the
        // app's public address (Email:FrontendBaseUrl) there is none to give.
        if (request.Html != null && !request.ForOwnTeam && mail.UnsubscribeUrl == null)
            return new Error("Email.NoUnsubscribeLink", "This email cannot carry its unsubscribe link (the server's Email:FrontendBaseUrl is not set), so it was not sent.");

        var id = Guid.NewGuid();
        var replyDomain = _settings.CapturesReplies ? _settings.ReplyDomain() : null;
        var token = replyDomain == null ? null : NewReplyToken();
        var replyTo = new List<string>();
        // A sender the request names (the member portal's, from Welcome & portal) stands in for
        // the workspace's usual one: its from address only on a domain verified for the
        // workspace, so no workspace sends as a domain that is not its own.
        var fromAddress = VerifiedFromAddress(request.FromAddress, organizationId) ?? sender.FromAddress;
        var fromName = string.IsNullOrWhiteSpace(request.FromName) ? sender.WorkspaceName : OneLine(request.FromName);
        var ownReplyTo = request.ReplyTo?.Trim() is { Length: > 0 } asked && ValidationHelper.IsValidEmail(asked) ? asked : null;
        if (ownReplyTo != null) replyTo.Add(ownReplyTo);
        else if (sender.ReplyTo != null) replyTo.Add(sender.ReplyTo);
        // With reply capture on, a second Reply-To brings the answer into the CRM as well,
        // while the first still puts it in the workspace's inbox.
        if (token != null) replyTo.Add($"reply+{token}@{replyDomain}");

        var now = DateTime.UtcNow;
        var message = new OutboundMessage
        {
            Id = id,
            OrganizationId = organizationId,
            Channel = OutboundChannels.Email,
            Source = request.Source,
            SourceId = request.SourceId,
            Status = OutboundStatuses.Queued,
            // A person waiting gets the first attempt straight away, held so no
            // dispatcher takes it meanwhile; if this request dies, the hold runs out and
            // the dispatcher sends it.
            Attempts = request.PersonWaiting ? 1 : 0,
            ClaimedUntilUtc = request.PersonWaiting ? now.Add(ClaimFor) : null,
            NextAttemptAtUtc = !request.PersonWaiting && request.NotBeforeUtc is DateTime notBefore && notBefore > now ? notBefore : now,
            CreatedAtUtc = now,
            CreatedByUserId = request.CreatedByUserId,
            // A workspace's name may be 256 characters and the column holds 200: unclipped,
            // every email of a workspace with a longer name failed to queue.
            FromName = Clip(fromName, MaxFromName),
            FromAddress = fromAddress,
            ReplyTo = replyTo.Count == 0 ? null : string.Join(", ", replyTo),
            To = string.Join(", ", to),
            Cc = cc.Count == 0 ? null : string.Join(", ", cc),
            Bcc = bcc.Count == 0 ? null : string.Join(", ", bcc),
            RecipientName = to.Count == 1 ? Clip(values[MergeFields.Name], 200) : null,
            Subject = subject,
            Body = body,
            TextBody = mail.Text,
            HtmlBody = mail.Html,
            UnsubscribeUrl = mail.UnsubscribeUrl,
            OneClickUnsubscribe = mail.OneClick,
            Purpose = purpose,
            MessageIdHeader = $"<{id:N}@{MessageIdDomain(fromAddress)}>",
            ReplyToken = token,
            CountsAsResponse = request.CountsAsResponse,
            LeadId = request.LeadId,
            ContactId = request.ContactId,
            DealId = request.DealId,
            MemberId = request.MemberId,
        };
        var files = request.Attachments.Select(a => new OutboundAttachment
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            OutboundMessageId = id,
            FileName = Clip(a.FileName, 255) ?? "attachment",
            ContentType = Clip(a.ContentType, 100) ?? "application/octet-stream",
            Content = a.Content,
            CreatedAtUtc = now,
        }).ToList();
        await _messages.AddAsync(message, files, ct);
        if (!request.PersonWaiting) _signal.Notify();
        return message;
    }

    public async Task<Result<OutboundMessage>> QueuePlatformEmailAsync(PlatformEmailRequest request, CancellationToken ct = default)
    {
        var to = Addresses([request.To]);
        if (to.Count != 1) return new Error("Email.NoRecipient", "A platform email goes to one address.");
        if (!ValidationHelper.IsValidEmail(to[0])) return new Error("Email.InvalidAddress", $"\"{to[0]}\" is not a valid email address.");
        var subject = OneLine(request.Subject);
        if (subject.Length == 0) return new Error("Email.NoSubject", "Add a subject.");
        if (subject.Length > 300) subject = subject[..300];

        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var fromName = string.IsNullOrWhiteSpace(_settings.FromName) ? "CadenceE" : OneLine(_settings.FromName);
        var message = new OutboundMessage
        {
            Id = id,
            // No workspace and nobody behind it: no workspace's filter shows it, and no
            // suppression list, timeline or bell is involved when the dispatcher sends it.
            OrganizationId = null,
            CreatedByUserId = null,
            Channel = OutboundChannels.Email,
            Source = request.Source,
            Status = OutboundStatuses.Queued,
            NextAttemptAtUtc = now,
            CreatedAtUtc = now,
            FromName = Clip(fromName, MaxFromName),
            To = to[0],
            Subject = subject,
            Body = request.Body,
            TextBody = request.Body,
            HtmlBody = request.Html ?? PlainTextEmail.ToHtml(request.Body),
            MessageIdHeader = $"<{id:N}@{MessageIdDomain(null)}>",
        };
        await _messages.AddAsync(message, ct);
        _signal.Notify();
        return message;
    }

    public async Task QueueAsync(Guid? organizationId, string eventName, object payload, CancellationToken ct = default)
    {
        if (organizationId is not Guid org) return;
        try
        {
            // Nothing to queue for a workspace that posts nowhere; one that sets an
            // address later starts with the events after that.
            var workspace = await _organizations.GetByIdAsync(org, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(workspace?.OutboundWebhookUrl)) return;
            var now = DateTime.UtcNow;
            // Not the request's token: the save that raised the event has happened, and a
            // client that hangs up now must not take its event with it.
            await _messages.AddAsync(new OutboundMessage
            {
                Id = Guid.NewGuid(),
                OrganizationId = org,
                Channel = OutboundChannels.Webhook,
                Source = OutboundSources.Webhook,
                Status = OutboundStatuses.Queued,
                NextAttemptAtUtc = now,
                CreatedAtUtc = now,
                EventName = eventName,
                // Serialized as it always was, so a receiver's mapping of the fields still holds.
                PayloadJson = JsonSerializer.Serialize(payload),
            }, CancellationToken.None);
            _signal.Notify();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Outbound webhook {Event} for {OrganizationId} could not be queued", eventName, org);
        }
    }

    // ── Sending ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The language a member's marketing footer is in: theirs, else English (see
    /// <see cref="AppLanguages.ForMember"/>). The words above it are whatever staff wrote.
    /// </summary>
    private async Task<string> MemberLanguageAsync(Guid organizationId, Guid memberId, CancellationToken ct) =>
        AppLanguages.ForMember(_members == null ? null : await _members.PreferredLanguageAsync(organizationId, memberId, ct));

    public Task<OutboxAttempt> SendNowAsync(OutboundMessage message, CancellationToken ct = default) =>
        AttemptEmailAsync(message, personWaiting: true, ct);

    public async Task ProcessAsync(DueOutboundMessage due, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (!await _messages.TryClaimAsync(due.Id, due.Attempts, now, now.Add(ClaimFor), ct)) return;
        var message = await _messages.GetInAnyWorkspaceAsync(due.Id, ct);
        if (message == null) return;
        // The dispatcher sends for every workspace and starts in none. Everything this
        // attempt reads (the suppression list, the lead, the enrollment) is the message's own.
        using var acting = _tenant?.ActFor(message.OrganizationId, message.CreatedByUserId);

        try
        {
            if (message.Channel == OutboundChannels.Webhook) await AttemptWebhookAsync(message, ct);
            else await AttemptEmailAsync(message, personWaiting: false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Something of ours failed before the attempt was recorded: it is tried again
            // like a send that did not go through.
            _logger.LogError(ex, "Outbox message {MessageId} could not be attempted", message.Id);
            if (message.Status != OutboundStatuses.Queued) return;
            try
            {
                await RetryLaterAsync(message, "Cadence could not finish this attempt; it will try again.", personWaiting: false, ct);
            }
            catch (Exception saveEx) when (saveEx is not OperationCanceledException)
            {
                _logger.LogError(saveEx, "Outbox message {MessageId} could not be put back; its claim will run out instead", message.Id);
            }
        }
    }

    private async Task<OutboxAttempt> AttemptEmailAsync(OutboundMessage message, bool personWaiting, CancellationToken ct)
    {
        var to = Addresses(Split(message.To));
        var cc = Addresses(Split(message.Cc));
        var bcc = Addresses(Split(message.Bcc));

        // The person it was for may have been deleted while it waited, after an erasure
        // request, say, or with the import that brought them in undone. A message about
        // someone the workspace no longer holds does not go.
        if (await GoneAsync(message, ct) is { } gone)
        {
            Stop(message, OutboundStatuses.Cancelled, gone);
            await _messages.SaveAsync(ct);
            _logger.LogInformation("Outbox email {MessageId} was not sent: {Reason}", message.Id, gone);
            if (!personWaiting && message.CountsAsResponse)
                await TellCreatorAsync(message, "An email was not sent", gone, ct);
            return new OutboxAttempt(OutboxAttemptResult.Suppressed, gone, "Email.RecordGone");
        }

        // A sequence's email waits here while the mail server does not take it, for up to
        // two days. If the person answered meanwhile, or someone stopped or removed the
        // enrollment, the sequence has ended, and its email must not follow the answer.
        if (await SequenceStoppedAsync(message, ct) is { } stopped)
        {
            Stop(message, OutboundStatuses.Cancelled, stopped);
            await _messages.SaveAsync(ct);
            _logger.LogInformation("Outbox email {MessageId} was not sent: {Reason}", message.Id, stopped);
            return new OutboxAttempt(OutboxAttemptResult.Suppressed, stopped, "Email.SequenceStopped");
        }

        // Staff stopped the campaign this email is part of: what had not gone by then does not go.
        if (await CampaignStoppedAsync(message, ct) is { } halted)
        {
            Stop(message, OutboundStatuses.Cancelled, halted);
            await _messages.SaveAsync(ct);
            _logger.LogInformation("Outbox email {MessageId} was not sent: {Reason}", message.Id, halted);
            return new OutboxAttempt(OutboxAttemptResult.Suppressed, halted, "Email.CampaignStopped");
        }

        // Asked again at the moment it goes: someone may have unsubscribed or bounced
        // since it was queued, and a "stop" has to win over a message already waiting.
        if (message.OrganizationId is Guid org
            && await RefusalAsync(org, to.Concat(cc).Concat(bcc).ToList(), message.LeadId, message.ContactId, message.Purpose, message.MemberId, ct) is { } refusal)
        {
            Stop(message, OutboundStatuses.Suppressed, refusal.Description);
            await _messages.SaveAsync(ct);
            _logger.LogInformation("Outbox email {MessageId} was not sent: {Reason}", message.Id, refusal.Description);
            // The person who wrote it was told it was on its way.
            if (!personWaiting && message.CountsAsResponse)
                await TellCreatorAsync(message, "An email was not sent", refusal.Description, ct);
            return new OutboxAttempt(OutboxAttemptResult.Suppressed, refusal.Description, refusal.Code);
        }

        var attachments = (await _messages.AttachmentsAsync(message.Id, ct))
            .Select(a => new EmailAttachment(a.FileName, a.ContentType, a.Content)).ToList();
        var result = await _email.SendOutboxAsync(new OutboxEmail(
            message.FromName, message.FromAddress, Split(message.ReplyTo), to, cc, bcc, message.RecipientName,
            message.Subject ?? "", message.TextBody ?? "", message.HtmlBody ?? "", message.MessageIdHeader ?? $"<{message.Id:N}@{MessageIdDomain(null)}>",
            message.UnsubscribeUrl, message.Id, message.OneClickUnsubscribe, attachments.Count == 0 ? null : attachments), ct);
        message.LastStatusCode = result.Code;

        switch (result.Outcome)
        {
            case OutboxSendOutcome.Sent:
                message.Status = OutboundStatuses.Sent;
                message.SentAtUtc = DateTime.UtcNow;
                message.NextAttemptAtUtc = null;
                message.ClaimedUntilUtc = null;
                message.LastError = null;
                await _messages.SaveAsync(ct);
                await WriteTimelineAsync(message, ct);
                return new OutboxAttempt(OutboxAttemptResult.Sent);

            case OutboxSendOutcome.NotConfigured when personWaiting:
                // The person is told it was not sent and may send it another way, so it
                // must not go later as well. Unattended mail waits for the server instead.
                Stop(message, OutboundStatuses.Failed, result.Error);
                await _messages.SaveAsync(ct);
                return new OutboxAttempt(OutboxAttemptResult.NotConfigured, result.Error);

            case OutboxSendOutcome.Rejected:
                Stop(message, OutboundStatuses.Failed, result.Error);
                await _messages.SaveAsync(ct);
                await AfterGivingUpAsync(message, personWaiting, ct);
                return new OutboxAttempt(OutboxAttemptResult.Failed, result.Error);

            default:
                return await RetryLaterAsync(message, result.Error ?? "The mail server did not take it.", personWaiting, ct);
        }
    }

    private async Task AttemptWebhookAsync(OutboundMessage message, CancellationToken ct)
    {
        // A handoff goes to the workspace's onboarding address, signed with its secret;
        // every other event to its events address.
        var onboarding = message.Source == OutboundSources.Onboarding;
        string? address, secret;
        if (onboarding)
        {
            var settings = message.OrganizationId is Guid org && _onboarding != null ? await _onboarding.GetSettingsAsync(org, ct) : null;
            (address, secret) = (settings?.WebhookUrl?.Trim(), settings?.WebhookSecret);
            if (string.IsNullOrEmpty(address) || string.IsNullOrWhiteSpace(secret))
            {
                Stop(message, OutboundStatuses.Cancelled, "The workspace took away its portal's address or secret before this handoff went.");
                await _messages.SaveAsync(ct);
                return;
            }
        }
        else
        {
            var workspace = message.OrganizationId is Guid org ? await _organizations.GetByIdAsync(org, ct) : null;
            (address, secret) = (workspace?.OutboundWebhookUrl?.Trim(), workspace?.OutboundWebhookSecret);
            if (string.IsNullOrEmpty(address))
            {
                Stop(message, OutboundStatuses.Cancelled, "The workspace stopped posting events before this one went.");
                await _messages.SaveAsync(ct);
                return;
            }
        }
        // Checked again here: the address was public when it was saved, and is checked
        // once more on the address actually dialled.
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !PublicAddress.LooksPublic(uri))
        {
            Stop(message, OutboundStatuses.Failed, "The workspace's address is not a public https URL.");
            await _messages.SaveAsync(ct);
            return;
        }

        var body = WebhookBody(message, DateTime.UtcNow);
        var headers = new Dictionary<string, string>
        {
            ["X-Cadence-Event"] = message.EventName ?? "",
            // The same for every attempt at one event, so a receiver can drop a repeat.
            ["X-Cadence-Event-Id"] = message.Id.ToString("D"),
        };
        if (!string.IsNullOrWhiteSpace(secret))
        {
            headers["X-Cadence-Signature"] = Signature(secret, body);
            // With the time signed in, so a receiver can refuse an old post replayed at it.
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            headers[WebhookSigning.TimestampHeader] = timestamp.ToString(CultureInfo.InvariantCulture);
            headers[WebhookSigning.SignatureHeader] = WebhookSigning.Sign(secret, timestamp, body);
        }

        var answer = await _webhooks.PostAsync(uri, body, headers, ct);
        message.LastStatusCode = answer.StatusCode;
        if (answer.Succeeded)
        {
            message.Status = OutboundStatuses.Sent;
            message.SentAtUtc = DateTime.UtcNow;
            message.NextAttemptAtUtc = null;
            message.ClaimedUntilUtc = null;
            message.LastError = null;
            await _messages.SaveAsync(ct);
            return;
        }
        if (answer.StatusCode == 410)
        {
            // Zapier and others answer 410 for a hook that has been deleted.
            Stop(message, OutboundStatuses.Failed, "The receiver answered 410 Gone: the address no longer takes events.");
            await _messages.SaveAsync(ct);
            return;
        }
        await RetryLaterAsync(message, answer.Error ?? $"The receiver answered {answer.StatusCode}.", personWaiting: false, ct);
    }

    /// <summary>
    /// The body posted for one attempt. eventName, payload and sentAtUtc are the fields
    /// receivers have always had; id (the same on every attempt), organizationId and
    /// occurredAtUtc came with the outbox.
    /// </summary>
    internal static string WebhookBody(OutboundMessage message, DateTime sentAtUtc)
    {
        using var payload = JsonDocument.Parse(string.IsNullOrWhiteSpace(message.PayloadJson) ? "{}" : message.PayloadJson);
        return JsonSerializer.Serialize(new
        {
            eventName = message.EventName,
            payload = payload.RootElement,
            sentAtUtc,
            id = message.Id,
            organizationId = message.OrganizationId,
            occurredAtUtc = message.CreatedAtUtc,
        });
    }

    /// <summary>Hex HMAC-SHA256 of the body with the workspace's secret, as X-Cadence-Signature has always been.</summary>
    internal static string Signature(string secret, string body) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private async Task<OutboxAttempt> RetryLaterAsync(OutboundMessage message, string error, bool personWaiting, CancellationToken ct)
    {
        message.LastError = Clip(error, 1000);
        message.ClaimedUntilUtc = null;
        if (message.Attempts >= MaxAttempts)
        {
            message.Status = OutboundStatuses.Failed;
            message.NextAttemptAtUtc = null;
            await _messages.SaveAsync(ct);
            _logger.LogWarning("Outbox message {MessageId} failed after {Attempts} attempts: {Error}", message.Id, message.Attempts, message.LastError);
            await AfterGivingUpAsync(message, personWaiting: false, ct);
            return new OutboxAttempt(OutboxAttemptResult.Failed, message.LastError);
        }
        message.NextAttemptAtUtc = DateTime.UtcNow.Add(RetryDelay(message.Attempts));
        await _messages.SaveAsync(ct);
        return new OutboxAttempt(OutboxAttemptResult.Queued, message.LastError);
    }

    /// <summary>
    /// The wait after <paramref name="attemptsMade"/> attempts, give or take a tenth so
    /// that messages that failed together are not all tried again in the same second.
    /// </summary>
    internal static TimeSpan RetryDelay(int attemptsMade)
    {
        var delay = RetryDelays[Math.Clamp(attemptsMade - 1, 0, RetryDelays.Length - 1)];
        return TimeSpan.FromTicks((long)(delay.Ticks * (0.9 + Random.Shared.NextDouble() * 0.2)));
    }

    /// <summary>
    /// A message the outbox has given up on. A sequence does not carry on as if its
    /// email had gone, and whoever queued it hears about it, unless they were told already.
    /// </summary>
    private async Task AfterGivingUpAsync(OutboundMessage message, bool personWaiting, CancellationToken ct)
    {
        if (message.Channel != OutboundChannels.Email) return;
        try
        {
            if (message.Source == OutboundSources.Sequence && message.SourceId is Guid enrollmentId)
            {
                // Completed too: a sequence whose last email never arrived did not complete.
                var enrollment = await _targets.GetEnrollmentAsync(enrollmentId, message.OrganizationId, ct);
                if (enrollment is { Status: "active" or "paused" or "completed" })
                {
                    enrollment.Status = "stopped";
                    enrollment.NextActionAtUtc = null;
                    await _targets.SaveEnrollmentAsync(enrollment, ct);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The sequence behind outbox email {MessageId} could not be stopped", message.Id);
        }
        // A campaign's failures are counted on the campaign, one figure for all its members;
        // a notification for each would bury the sender under hundreds of them.
        if (!personWaiting && message.Source != OutboundSources.Campaign)
            await TellCreatorAsync(message, "An email could not be sent", message.LastError ?? "It did not go through.", ct);
    }

    /// <summary>A notification to whoever queued the message, or the workspace's owner when they have left.</summary>
    private async Task TellCreatorAsync(OutboundMessage message, string title, string reason, CancellationToken ct)
    {
        try
        {
            if (message.OrganizationId is not Guid org) return;
            Guid? recipient = message.CreatedByUserId is Guid creator && await _organizations.GetMemberRoleAsync(creator, org, ct) != null
                ? creator
                : (await _organizations.GetByIdAsync(org, ct))?.OwnerUserId;
            if (recipient is not Guid userId) return;
            await _notifications.CreateAsync(userId, org, new CreateNotificationRequest(
                "system", title, Clip($"\"{message.Subject}\" to {message.To}: {reason}", 1000), RecordLink(message),
                SourceKey: $"outbox:{message.Id}"), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Nobody could be told about outbox email {MessageId}", message.Id);
        }
    }

    /// <summary>
    /// The email on the record's timeline, once, now that it has gone. A person's email
    /// is their response, as when they log one by hand: the first-response clock stops
    /// and the person's sequence ends. Sequence and automation mail is automated.
    /// </summary>
    private async Task WriteTimelineAsync(OutboundMessage message, CancellationToken ct)
    {
        if (message.LeadId == null && message.ContactId == null && message.DealId == null) return;
        try
        {
            var author = message.CreatedByUserId
                ?? (message.OrganizationId is Guid org ? (await _organizations.GetByIdAsync(org, ct))?.OwnerUserId : null);
            if (author is not Guid userId) return;
            var created = await _activities.CreateAsync(userId, message.OrganizationId, new CreateActivityRequest
            {
                Type = "email",
                // As each sender wrote it before: "Email: …" for what a person sent from
                // the composer, the subject alone for a sequence's email.
                Subject = Clip(message.CountsAsResponse ? $"Email: {message.Subject}" : message.Subject, 200),
                Body = message.Body,
                LeadId = message.LeadId,
                ContactId = message.ContactId,
                DealId = message.DealId,
                Participants = Clip(string.Join(", ", Split(message.To).Concat(Split(message.Cc))), 500),
                // The timeline shows which way an email went, as for one logged by hand.
                Direction = ActivityFacts.Outbound,
                IsAutomated = !message.CountsAsResponse,
            }, ct);
            if (created.IsSuccess)
            {
                message.ActivityId = created.Value.Id;
                await _messages.SaveAsync(ct);
            }
            else
            {
                _logger.LogWarning("Outbox email {MessageId} went, but its timeline entry was refused: {Error}", message.Id, created.Error.Description);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Outbox email {MessageId} went, but its timeline entry could not be written", message.Id);
        }
    }

    // ── People ────────────────────────────────────────────────────────────────

    public async Task<Result> CancelAsync(Guid id, Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        var message = await _messages.GetAsync(id, ct);
        if (message == null || message.OrganizationId != organizationId || message.Channel != OutboundChannels.Email)
            return new Error("Email.NotFound", "That email does not exist.");
        if (message.CreatedByUserId != userId
            && !await _organizations.HasPermissionAsync(userId, organizationId, Domain.Common.MemberPermissions.ManageSettings, ct))
            return new Error("Email.NotOwner", "Only whoever sent it, or someone who manages the workspace's settings, can cancel it.");
        if (message.Status != OutboundStatuses.Queued)
            return new Error("Email.Conflict", message.Status == OutboundStatuses.Sent ? "It has already gone." : "It is no longer waiting to be sent.");
        if (!await _messages.TryCancelAsync(id, DateTime.UtcNow, ct))
            return new Error("Email.Conflict", "It is being sent right now, so it may already have gone.");
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<WebhookDeliveryDto>>> WebhookDeliveriesAsync(Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        // The same people who may change where events go.
        if (!await _organizations.HasPermissionAsync(userId, organizationId, Domain.Common.MemberPermissions.ManageSettings, ct))
            return DomainErrors.Permission.Missing(Domain.Common.MemberPermissions.ManageSettings);
        var rows = await _messages.WebhookDeliveriesAsync(organizationId, 50, ct);
        return rows.Select(m => new WebhookDeliveryDto(
            m.Id, m.EventName ?? "", m.Status, m.Attempts, m.LastStatusCode, m.LastError, m.CreatedAtUtc, m.SentAtUtc,
            m.Status == OutboundStatuses.Queued ? m.NextAttemptAtUtc : null)).ToList();
    }

    public Task<bool> HasQueuedAsync(Guid sourceId, CancellationToken ct = default) => _messages.HasQueuedAsync(sourceId, ct);

    // ── Rules ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Why nothing may go to these people, or null: the one suppression list every sender
    /// reads. A person marked do not contact (an unsubscribe marks them so) by their
    /// address, or through the lead or contact the message is about; and an address the
    /// mail service reported as bounced, invalid or complaining.
    /// </summary>
    /// <remarks>
    /// For a club member, what the message is for decides the rest. Marketing goes only to
    /// a member whose standing answer for marketing by email is yes. A service message (a
    /// statement, a booking confirmation) goes whatever they said about marketing, and do
    /// not contact, an objection to sales outreach, does not stop it either; what the mail
    /// service reported about the address still does, since the mail would not arrive.
    /// </remarks>
    public async Task<Error?> RefusalAsync(Guid organizationId, IReadOnlyList<string> addresses, Guid? leadId, Guid? contactId, string? purpose, Guid? memberId, CancellationToken ct = default)
    {
        if (purpose == ConsentPurposes.Marketing)
        {
            // Without the rules there is no way to show the member agreed, so nothing goes.
            if (memberId is not Guid member || _members == null)
                return new Error("Consent.Missing", "This member has not agreed to marketing by email, so nothing was sent.");
            if (await _members.MarketingRefusalAsync(organizationId, member, ConsentChannels.Email, ct) is { } no)
                return new Error(no.Code, no.Reason);
        }
        if (purpose != ConsentPurposes.Service)
        {
            if (await _contacts.FindDoNotContactAddressAsync(organizationId, addresses, ct) is { } stopped)
                return new Error(DomainErrors.Contact.DoNotContact.Code, $"{stopped} is marked do not contact, so nothing was sent.");
            if (await _contacts.IsDoNotContactAsync(organizationId, leadId, contactId, ct))
                return new Error(DomainErrors.Contact.DoNotContact.Code, "This person is marked do not contact, so nothing was sent.");
        }
        if (await _messages.FindSuppressionAsync(organizationId, addresses, ct) is { } suppressed)
        {
            // An erasure leaves a fingerprint, not the address: name the address it matched.
            var address = ErasedAddresses.IsKey(suppressed.Email)
                ? addresses.FirstOrDefault(a => ErasedAddresses.Key(a) == suppressed.Email) ?? "This address"
                : suppressed.Email;
            return new Error("Email.Suppressed", $"{address} {SuppressedBecause(suppressed)}, so email to it is suppressed and nothing was sent.");
        }
        return null;
    }

    /// <summary>Why the lead, contact or member a message is about no longer counts, or null while it does.</summary>
    private async Task<string?> GoneAsync(OutboundMessage message, CancellationToken ct)
    {
        if (message.OrganizationId is not Guid org) return null;
        if (message.LeadId is Guid leadId && await _targets.TargetStateAsync("lead", leadId, org, ct) is { Exists: false })
            return "The lead it was for has been deleted, so it was not sent.";
        if (message.ContactId is Guid contactId && await _targets.TargetStateAsync("contact", contactId, org, ct) is { Exists: false })
            return "The contact it was for has been deleted, so it was not sent.";
        if (message.MemberId is Guid memberId && _members != null && !await _members.MemberExistsAsync(org, memberId, ct))
            return "The member it was for has been removed, so it was not sent.";
        return null;
    }

    /// <summary>
    /// Why the sequence behind a message has ended since the step queued it, or null while
    /// it runs. Only a stopped or removed enrollment has ended: a paused one keeps its
    /// place, and a completed one finished the steps this email belongs to.
    /// </summary>
    private async Task<string?> SequenceStoppedAsync(OutboundMessage message, CancellationToken ct)
    {
        if (message.Source != OutboundSources.Sequence || message.SourceId is not Guid enrollmentId) return null;
        var enrollment = await _targets.GetEnrollmentAsync(enrollmentId, message.OrganizationId, ct);
        if (enrollment == null) return "The person was taken out of the sequence before it went, so it was not sent.";
        return string.Equals(enrollment.Status, "stopped", StringComparison.OrdinalIgnoreCase)
            ? "The sequence stopped before it went (a reply, say), so it was not sent."
            : null;
    }

    /// <summary>Why a campaign's email does not go now that staff stopped the campaign, or null while it may.</summary>
    private async Task<string?> CampaignStoppedAsync(OutboundMessage message, CancellationToken ct)
    {
        if (_campaigns == null || message.Source != OutboundSources.Campaign
            || message.SourceId is not Guid campaignId || message.OrganizationId is not Guid org) return null;
        return await _campaigns.StatusAsync(org, campaignId, ct) == CampaignStatuses.Stopped
            ? "The campaign was stopped before this email went, so it was not sent."
            : null;
    }

    private static string SuppressedBecause(EmailSuppression suppression)
    {
        var on = suppression.CreatedAtUtc.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        return suppression.Reason switch
        {
            EmailSuppressionReasons.SpamReport => $"marked this workspace's email as spam on {on}",
            EmailSuppressionReasons.Invalid => $"was refused by the mail service as not deliverable on {on}",
            EmailSuppressionReasons.Unsubscribed => $"unsubscribed through the mail service on {on}",
            EmailSuppressionReasons.Erased => $"belongs to a person erased at their request on {on}",
            _ => $"bounced on {on}",
        };
    }

    private async Task<IReadOnlyDictionary<string, string?>> MergeValuesAsync(
        OutboundEmailRequest request, IReadOnlyList<string> to, OutreachSender sender, CancellationToken ct)
    {
        SequenceTargetState? record = null;
        if (request.LeadId is Guid leadId) record = await _targets.TargetStateAsync("lead", leadId, request.OrganizationId, ct);
        else if (request.ContactId is Guid contactId) record = await _targets.TargetStateAsync("contact", contactId, request.OrganizationId, ct);
        var known = record is { Exists: true } ? record : null;
        return MergeFields.For(
            known?.Name ?? request.RecipientName,
            known?.Email ?? (to.Count == 1 ? to[0] : null),
            known?.CompanyName,
            sender.SenderName,
            sender.WorkspaceName);
    }

    private static Error UnfilledError(IReadOnlyList<string> unfilled)
    {
        var list = string.Join(", ", unfilled);
        var example = unfilled[0].TrimEnd('}') + "|…}}";
        return new Error("Email.MergeField", unfilled.Count == 1
            ? $"This email uses {list}, which has nothing to fill it with here, so it was not sent. Fill it in on the record, remove it, or give it a fallback: {example}"
            : $"This email uses {list}, which have nothing to fill them with here, so it was not sent. Fill them in on the record, remove them, or give each a fallback: {example}");
    }

    private string MessageIdDomain(string? fromAddress)
    {
        var address = (string.IsNullOrWhiteSpace(fromAddress) ? _settings.FromAddress : fromAddress) ?? "";
        var at = address.LastIndexOf('@');
        var domain = at < 0 ? "" : address[(at + 1)..].Trim().ToLowerInvariant();
        return domain.Length == 0 ? "cadence.invalid" : domain;
    }

    /// <summary>Random enough that nobody can guess another message's reply address: 105 bits, written in lower case, as mail systems may fold case.</summary>
    internal static string NewReplyToken()
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var bytes = RandomNumberGenerator.GetBytes(21);
        return string.Concat(bytes.Select(b => alphabet[b % 32]));
    }

    private static void Stop(OutboundMessage message, string status, string? why)
    {
        message.Status = status;
        message.NextAttemptAtUtc = null;
        message.ClaimedUntilUtc = null;
        message.LastError = Clip(why, 1000);
    }

    private static string? RecordLink(OutboundMessage message) =>
        message.LeadId is Guid lead ? $"/leads/{lead}"
        : message.ContactId is Guid contact ? $"/contacts/{contact}"
        : message.DealId is Guid deal ? $"/deals/{deal}"
        : message.MemberId is Guid member ? $"/members/{member}"
        : null;

    /// <summary>"a@x.ch, b@y.ch; c@z.ch" or a list → each address once, trimmed.</summary>
    internal static List<string> Addresses(IEnumerable<string>? list) =>
        (list ?? [])
            .SelectMany(a => (a ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static IReadOnlyList<string> Split(string? list) =>
        string.IsNullOrWhiteSpace(list) ? [] : list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>A from address a request names, when the mail service has verified its domain for this workspace; else null.</summary>
    private string? VerifiedFromAddress(string? address, Guid organizationId)
    {
        var value = (address ?? "").Trim();
        if (value.Length == 0 || !ValidationHelper.IsValidEmail(value)) return null;
        return _settings.IsVerifiedSendingDomain(value[(value.LastIndexOf('@') + 1)..], organizationId) ? value.ToLowerInvariant() : null;
    }

    /// <summary>A line break in a subject would start a new header line, so a subject stays one line.</summary>
    internal static string OneLine(string? text) =>
        string.Join(' ', (text ?? "").Split('\r', '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();

    private static string? Clip(string? text, int max) =>
        text == null ? null : text.Length <= max ? text : text[..max];
}
