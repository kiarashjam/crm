using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <summary>Someone a website referred whom the workspace already has: their converted lead and their club member, either of which may be none.</summary>
public sealed record KnownPerson(Guid? LeadId, Guid? MemberId);

public interface ILeadOpsService
{
    Task<IReadOnlyList<ScoringRuleDto>> GetScoringRulesAsync(Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<ScoringRuleDto>> SaveScoringRulesAsync(Guid? organizationId, IReadOnlyList<ScoringRuleDto> rules, CancellationToken ct = default);
    Task<IReadOnlyList<AssignmentRuleDto>> GetAssignmentRulesAsync(Guid? organizationId, CancellationToken ct = default);
    Task<Result<AssignmentRuleDto>> SaveAssignmentRuleAsync(Guid? organizationId, AssignmentRuleDto rule, CancellationToken ct = default);
    Task DeleteAssignmentRuleAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<TerritoryDto>> GetTerritoriesAsync(Guid? organizationId, CancellationToken ct = default);
    Task<TerritoryDto> SaveTerritoryAsync(Guid? organizationId, TerritoryDto territory, CancellationToken ct = default);
    Task DeleteTerritoryAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<QueueDto>> GetQueuesAsync(Guid? organizationId, CancellationToken ct = default);
    Task<QueueDto> SaveQueueAsync(Guid? organizationId, QueueDto queue, CancellationToken ct = default);
    Task DeleteQueueAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<SlaSettingsDto> GetSlaAsync(Guid? organizationId, CancellationToken ct = default);
    Task<SlaSettingsDto> SetSlaAsync(Guid? organizationId, int hours, CancellationToken ct = default);
    Task<IReadOnlyList<CaptureFormDto>> GetFormsAsync(Guid? organizationId, CancellationToken ct = default);
    Task<CaptureFormDto> CreateFormAsync(Guid userId, Guid? organizationId, string name, CancellationToken ct = default);
    /// <remarks><paramref name="language"/>: the language the form is read in, for the standard words it shows.</remarks>
    Task<PublicCaptureFormDto?> GetPublicFormAsync(string token, string? language = null, CancellationToken ct = default);
    Task<Result<PublicCaptureReceipt>> CaptureAsync(string token, PublicCaptureRequest request, CancellationToken ct = default);
    /// <summary>
    /// When an open lead with this email already exists, record the new inquiry on
    /// it and tell its owner, and return its id. Null when there is no such lead.
    /// </summary>
    Task<Guid?> AttachInquiryAsync(Guid? organizationId, Guid actingUserId, string email, string source, string summary, CancellationToken ct = default);
    /// <summary>
    /// As <see cref="AttachInquiryAsync"/>, for an establishment: the open lead for the
    /// same place (its name in its city), else one with its email.
    /// </summary>
    Task<Guid?> AttachEstablishmentInquiryAsync(Guid? organizationId, Guid actingUserId, string name, string? city, string? email, string source, string summary, CancellationToken ct = default);
    /// <summary>
    /// A website says someone else referred an open lead that already has a referrer. The first
    /// keeps the credit; the new one is written on the lead (its timeline and its history), so the
    /// team can decide who gets it by changing "Referred by".
    /// </summary>
    /// <param name="referral">"Also referred by Anna Muster (anna@…) · referral code P46-7KQ".</param>
    Task NoteAnotherReferrerAsync(Guid organizationId, Guid actingUserId, Guid leadId, string referral, CancellationToken ct = default);

    /// <summary>
    /// A website refers someone the workspace already has: a club member (pending or active), or
    /// a lead converted with no member who has left since. No lead is made for them, which would
    /// put a stranger's lead in front of the team for their own member; the referral is written on
    /// their converted lead and on their member's history instead. Null when they are not known
    /// that way, and a lead is to be made as for anyone.
    /// </summary>
    Task<KnownPerson?> RecordReferralOfKnownPersonAsync(Guid organizationId, Guid actingUserId, string email, string referral, CancellationToken ct = default);
    Task<IReadOnlyList<LeadStatusEventDto>> HistoryAsync(Guid leadId, Guid userId, Guid? organizationId, CancellationToken ct = default);
    Task<Result<BulkLeadUpdateResult>> BulkUpdateAsync(Guid userId, Guid? organizationId, BulkLeadUpdateRequest request, CancellationToken ct = default);
    Task<ConversionReportDto> ConversionReportAsync(Guid? organizationId, CancellationToken ct = default);
    Task NotifyOverdueAsync(CancellationToken ct = default);
    Task<bool> RecordEmailOpenAsync(Guid leadId, CancellationToken ct = default);
    Task<int> RescoreOpenLeadsAsync(CancellationToken ct = default);
}

public sealed class LeadOpsService : ILeadOpsService
{
    private readonly ILeadOpsRepository _ops;
    private readonly ILeadService _leads;
    private readonly ILeadRepository _leadRepository;
    private readonly INotificationService _notifications;
    private readonly ILeadAutomation _automation;
    private readonly IActivityService _activities;
    private readonly IOrganizationRepository? _organizations;
    private readonly ICollaborationNotifier? _collaboration;
    private readonly ITenantContext? _tenant;
    private readonly IPrivacySettings? _privacy;
    private readonly IConsentRepository? _consent;
    private readonly IAuditRepository? _audit;

    /// <summary>Who the history names for what a website posted: nobody on the team did it.</summary>
    internal const string WebsiteActor = "Website";

    public LeadOpsService(
        ILeadOpsRepository ops,
        ILeadService leads,
        ILeadRepository leadRepository,
        INotificationService notifications,
        ILeadAutomation automation,
        IActivityService activities,
        IOrganizationRepository? organizations = null,
        ICollaborationNotifier? collaboration = null,
        ITenantContext? tenant = null,
        IPrivacySettings? privacy = null,
        IConsentRepository? consent = null,
        IAuditRepository? audit = null)
    {
        _audit = audit;
        _ops = ops;
        _leads = leads;
        _leadRepository = leadRepository;
        _notifications = notifications;
        _automation = automation;
        _activities = activities;
        _organizations = organizations;
        _collaboration = collaboration;
        _tenant = tenant;
        _privacy = privacy;
        _consent = consent;
    }

    public async Task<IReadOnlyList<ScoringRuleDto>> GetScoringRulesAsync(Guid? organizationId, CancellationToken ct = default)
    {
        var rules = await _ops.GetScoringRulesAsync(organizationId, ct);
        // With none saved, show the built-ins — which is what scoring already uses
        // when an organisation has no active rules — WITHOUT writing them. Seeding
        // on read meant two first loads at once each inserted a full set, and every
        // built-in rule then counted twice.
        if (rules.Count == 0)
            return LeadScoreCalculator.BuiltinRules().Select(ToDto).ToList();
        return rules.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<ScoringRuleDto>> SaveScoringRulesAsync(Guid? organizationId, IReadOnlyList<ScoringRuleDto> rules, CancellationToken ct = default)
    {
        var rows = rules.Select(r => new LeadScoringRule
        {
            // Always a new id: this is a replace-all, and reusing a client-supplied id
            // could collide with a row belonging to another organisation.
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Field = string.IsNullOrWhiteSpace(r.Field) ? "source" : r.Field.Trim(),
            MatchValue = r.MatchValue?.Trim(),
            Points = r.Points,
            IsActive = r.IsActive,
        }).ToList();
        await _ops.ReplaceScoringRulesAsync(organizationId, rows, ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<AssignmentRuleDto>> GetAssignmentRulesAsync(Guid? organizationId, CancellationToken ct = default)
    {
        var rules = await _ops.GetAssignmentRulesAsync(organizationId, ct);
        return rules.Select(ToDto).ToList();
    }

    public async Task<Result<AssignmentRuleDto>> SaveAssignmentRuleAsync(Guid? organizationId, AssignmentRuleDto rule, CancellationToken ct = default)
    {
        var existing = (await _ops.GetAssignmentRulesAsync(organizationId, ct)).FirstOrDefault(r => r.Id == rule.Id);
        // Only what changes is checked: a rule is sent back whole, also with a queue that was deleted since.
        if (rule.TerritoryId is Guid territoryId && territoryId != existing?.TerritoryId
            && (await _ops.GetTerritoriesAsync(organizationId, ct)).All(t => t.Id != territoryId))
            return DomainErrors.Link.TerritoryNotFound;
        if (rule.QueueId is Guid queueId && queueId != existing?.QueueId && !await IsQueueAsync(queueId, organizationId, ct))
            return DomainErrors.Link.QueueNotFound;

        var row = new LeadAssignmentRule
        {
            Id = rule.Id == Guid.Empty ? Guid.NewGuid() : rule.Id,
            OrganizationId = organizationId,
            Name = string.IsNullOrWhiteSpace(rule.Name) ? "Assignment rule" : rule.Name.Trim(),
            Kind = string.IsNullOrWhiteSpace(rule.Kind) ? "RoundRobin" : rule.Kind.Trim(),
            Priority = rule.Priority,
            SourceMatch = rule.SourceMatch?.Trim(),
            TerritoryId = rule.TerritoryId,
            QueueId = rule.QueueId,
            MemberUserIds = LeadAutomation.JoinIds(rule.MemberUserIds ?? Array.Empty<Guid>()),
            IsActive = rule.IsActive,
        };
        if (existing != null) row.LastIndex = existing.LastIndex;
        // An id that is not one of THIS organisation's rules is a new rule, never an
        // edit: the repository only ever updates within the organisation.
        else row.Id = Guid.NewGuid();
        await _ops.SaveAssignmentRuleAsync(row, ct);
        return ToDto(row);
    }

    public Task DeleteAssignmentRuleAsync(Guid id, Guid? organizationId, CancellationToken ct = default) =>
        _ops.DeleteAssignmentRuleAsync(id, organizationId, ct);

    public async Task<IReadOnlyList<TerritoryDto>> GetTerritoriesAsync(Guid? organizationId, CancellationToken ct = default) =>
        (await _ops.GetTerritoriesAsync(organizationId, ct)).Select(t => new TerritoryDto(t.Id, t.Name, t.Countries, t.Industries)).ToList();

    public async Task<TerritoryDto> SaveTerritoryAsync(Guid? organizationId, TerritoryDto territory, CancellationToken ct = default)
    {
        var row = new LeadTerritory
        {
            Id = territory.Id == Guid.Empty ? Guid.NewGuid() : territory.Id,
            OrganizationId = organizationId,
            Name = string.IsNullOrWhiteSpace(territory.Name) ? "Territory" : territory.Name.Trim(),
            Countries = territory.Countries?.Trim(),
            Industries = territory.Industries?.Trim(),
        };
        await _ops.SaveTerritoryAsync(row, ct);
        return new TerritoryDto(row.Id, row.Name, row.Countries, row.Industries);
    }

    public Task DeleteTerritoryAsync(Guid id, Guid? organizationId, CancellationToken ct = default) =>
        _ops.DeleteTerritoryAsync(id, organizationId, ct);

    public async Task<IReadOnlyList<QueueDto>> GetQueuesAsync(Guid? organizationId, CancellationToken ct = default) =>
        (await _ops.GetQueuesAsync(organizationId, ct))
            .Select(q => new QueueDto(q.Id, q.Name, LeadAutomation.ParseIds(q.MemberUserIds)))
            .ToList();

    public async Task<QueueDto> SaveQueueAsync(Guid? organizationId, QueueDto queue, CancellationToken ct = default)
    {
        var row = new LeadQueue
        {
            Id = queue.Id == Guid.Empty ? Guid.NewGuid() : queue.Id,
            OrganizationId = organizationId,
            Name = string.IsNullOrWhiteSpace(queue.Name) ? "Queue" : queue.Name.Trim(),
            MemberUserIds = LeadAutomation.JoinIds(queue.MemberUserIds ?? Array.Empty<Guid>()),
        };
        await _ops.SaveQueueAsync(row, ct);
        return new QueueDto(row.Id, row.Name, LeadAutomation.ParseIds(row.MemberUserIds));
    }

    public Task DeleteQueueAsync(Guid id, Guid? organizationId, CancellationToken ct = default) =>
        _ops.DeleteQueueAsync(id, organizationId, ct);

    private async Task<bool> IsQueueAsync(Guid id, Guid? organizationId, CancellationToken ct) =>
        (await _ops.GetQueuesAsync(organizationId, ct)).Any(q => q.Id == id);

    public async Task<SlaSettingsDto> GetSlaAsync(Guid? organizationId, CancellationToken ct = default) =>
        new(await _ops.GetSlaHoursAsync(organizationId, ct));

    public async Task<SlaSettingsDto> SetSlaAsync(Guid? organizationId, int hours, CancellationToken ct = default)
    {
        var clamped = Math.Clamp(hours, 1, 168);
        await _ops.SetSlaHoursAsync(organizationId, clamped, ct);
        return new SlaSettingsDto(clamped);
    }

    public async Task<IReadOnlyList<CaptureFormDto>> GetFormsAsync(Guid? organizationId, CancellationToken ct = default) =>
        (await _ops.GetFormsAsync(organizationId, ct)).Select(ToForm).ToList();

    public async Task<CaptureFormDto> CreateFormAsync(Guid userId, Guid? organizationId, string name, CancellationToken ct = default)
    {
        var form = new LeadCaptureForm
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            CreatedByUserId = userId,
            Name = string.IsNullOrWhiteSpace(name) ? "Website" : name.Trim(),
            PublicToken = Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant(),
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow,
            SuccessMessage = "Thanks. We'll be in touch.",
        };
        await _ops.SaveFormAsync(form, ct);
        return ToForm(form);
    }

    public async Task<PublicCaptureFormDto?> GetPublicFormAsync(string token, string? language = null, CancellationToken ct = default)
    {
        var form = await _ops.GetFormByTokenAsync(token, ct);
        if (form == null) return null;
        using var acting = _tenant?.ActFor(form.OrganizationId, form.CreatedByUserId);
        var consent = await ConsentAsync(form, ct);
        var workspaceLanguage = AppLanguages.Normalise(await WorkspaceLocaleAsync(form, ct));
        var words = AppLanguages.ForMember(language);
        return new PublicCaptureFormDto(form.Name, ThanksIn(form, words), consent.Mode,
            consent.Mode == MarketingConsentModes.Off ? null : ConsentTextIn(consent, words), workspaceLanguage,
            await LeadKindsOfAsync(form.OrganizationId, ct) ?? LeadKinds.Both);
    }

    private const string StandardThanks = "Thanks. We'll be in touch.";

    /// <summary>
    /// The form's thank-you: the workspace's own words as written, else the standard ones in the
    /// visitor's language. A new form is saved with the English standard words, which are read as
    /// the standard and not as the workspace's own.
    /// </summary>
    private static string ThanksIn(LeadCaptureForm form, string language) =>
        string.IsNullOrWhiteSpace(form.SuccessMessage) || form.SuccessMessage.Trim() == StandardThanks
            ? MemberTexts.T(language, "form.captureThanks")
            : form.SuccessMessage;

    /// <summary>The marketing checkbox's words: the workspace's own, else the standard ones in the visitor's language.</summary>
    private static string ConsentTextIn(FormConsentDto consent, string language) =>
        string.IsNullOrWhiteSpace(consent.Text) || consent.Text == FormConsentDefaults.Text
            ? MemberTexts.T(language, "form.captureConsent")
            : consent.Text;

    private async Task<string?> WorkspaceLocaleAsync(LeadCaptureForm form, CancellationToken ct) =>
        _organizations != null && form.OrganizationId is Guid org ? (await _organizations.GetByIdAsync(org, ct))?.Locale : null;

    /// <summary>Whether and how the form's workspace asks for marketing consent; optional when it set nothing.</summary>
    private async Task<FormConsentDto> ConsentAsync(LeadCaptureForm form, CancellationToken ct) =>
        _privacy != null && form.OrganizationId is Guid org
            ? await _privacy.FormConsentAsync(org, ct)
            : new FormConsentDto(MarketingConsentModes.Optional, FormConsentDefaults.Text);

    /// <summary>
    /// What the visitor said about news and offers, recorded on their lead through the consent
    /// records (source "form", with the words they were shown), whichever answer they gave.
    /// </summary>
    private async Task RecordConsentAsync(LeadCaptureForm form, FormConsentDto consent, Guid leadId, PublicCaptureRequest request, string language, CancellationToken ct)
    {
        if (_consent == null || form.OrganizationId is not Guid org || consent.Mode == MarketingConsentModes.Off) return;
        // The words as the visitor saw them, in the language they read the form in.
        var detail = $"Capture form \"{form.Name}\": \"{ConsentTextIn(consent, language)}\"";
        await _consent.AddCurrentAsync(new ConsentRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = org,
            SubjectType = ConsentSubjects.Lead,
            SubjectId = leadId,
            Channel = ConsentChannels.Email,
            Purpose = ConsentPurposes.Marketing,
            Granted = request.MarketingConsent == true,
            Source = ConsentSources.Form,
            Address = request.Email.Trim().ToLowerInvariant(),
            Detail = detail.Length <= 500 ? detail : detail[..499] + "…",
            RecordedAtUtc = DateTime.UtcNow,
        }, ct);
    }

    /// <summary>
    /// A stranger's submission from a public form.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Anyone holding the form's token — which is on a public website — can call
    /// this, so it reveals nothing. It used to answer a duplicate email with
    /// "An open lead with this email already exists (Jane Doe)": a lookup of any
    /// address's name for anyone who asked. And a success returned the whole lead,
    /// with the matched company (which companies the workspace holds), the
    /// assigned rep, the score and internal ids. Now every outcome a visitor can
    /// cause gets the same short receipt.
    /// </para>
    /// <para>
    /// A returning prospect is not an error. Their second inquiry used to be
    /// rejected and lost; it is now recorded on the lead they already have.
    /// </para>
    /// </remarks>
    public async Task<Result<PublicCaptureReceipt>> CaptureAsync(string token, PublicCaptureRequest request, CancellationToken ct = default)
    {
        var form = await _ops.GetFormByTokenAsync(token, ct);
        if (form == null) return DomainErrors.Lead.NotFound;
        // Nobody signs in on a public form: its token names the workspace the lead goes
        // to, and everything below reads and writes as that workspace.
        using var acting = _tenant?.ActFor(form.OrganizationId, form.CreatedByUserId);
        // The language the form was filled in: the thank-you, a refusal and the consent record are in
        // it. A post that does not say (an old page, a club's own form) is answered in English, as before.
        var language = AppLanguages.ForMember(request.Language);
        var receipt = new PublicCaptureReceipt(ThanksIn(form, language));

        // The hidden honeypot field: a person never sees it, a bot fills it.
        if (!string.IsNullOrWhiteSpace(request.Website)) return receipt;

        // A form whose whole point is to sign up for news may require the box; the page
        // shows it required, and a post without it is refused rather than kept half-agreed.
        var consent = await ConsentAsync(form, ct);
        if (consent.Mode == MarketingConsentModes.Required && request.MarketingConsent != true)
            return new Error("Lead.ConsentRequired", MemberTexts.T(language, "form.captureConsentRequired"));

        // Leads.Source is nvarchar(64) and a form name may be up to 120. Unclipped,
        // a form with a long name failed on every single submission.
        var source = Clip(form.Name.Trim(), 64);
        var summary = Summary(request);

        // What is asked for, where the workspace takes it. The public is told only that it
        // could not be saved: the workspace's settings are nobody else's business.
        var kind = LeadKindRules.Resolve(request.Kind, await LeadKindsOfAsync(form.OrganizationId, ct));
        if (kind.IsFailure)
            return new Error("Lead.CaptureFailed", "That could not be saved. Please check the details and try again.");

        // A returning visitor's answer about news and offers is recorded on the lead they
        // already have, as a new one's is on the lead made for them: for an establishment, the
        // person filling the form in is its contact person, whose consent this is.
        CreateLeadRequest lead;
        if (kind.Value == LeadKinds.Establishment)
        {
            if (string.IsNullOrWhiteSpace(request.EstablishmentName))
                return new Error("Lead.EstablishmentName", MemberTexts.T(language, "form.captureEstablishmentName"));
            var place = request.EstablishmentName.Trim();
            if (await AttachEstablishmentInquiryAsync(form.OrganizationId, form.CreatedByUserId, place, request.City, null, source, summary, ct) is Guid existingPlace)
            {
                await RecordConsentAsync(form, consent, existingPlace, request, language, ct);
                return receipt;
            }
            // The place is the lead; whoever filled the form in is its contact person.
            lead = new CreateLeadRequest
            {
                Kind = LeadKinds.Establishment,
                Name = place,
                Status = "New",
                Source = source,
                Country = request.Country?.Trim(),
                EstablishmentType = request.EstablishmentType,
                AddressLine = request.AddressLine?.Trim(),
                PostalCode = request.PostalCode?.Trim(),
                City = request.City?.Trim(),
                Website = request.BusinessWebsite?.Trim(),
                ContactPersonName = request.Name.Trim(),
                ContactPersonEmail = request.Email.Trim(),
                ContactPersonPhone = request.Phone?.Trim(),
                ContactPersonRole = string.IsNullOrWhiteSpace(request.JobTitle) ? null : Clip(request.JobTitle.Trim(), 100),
                // The language the form was filled in, when the page said: what Cadence writes to them in.
                Language = AppLanguages.Normalise(request.Language),
                AllowDuplicate = true,
            };
        }
        else
        {
            if (await AttachInquiryAsync(form.OrganizationId, form.CreatedByUserId, request.Email, source, summary, ct) is Guid existing)
            {
                await RecordConsentAsync(form, consent, existing, request, language, ct);
                return receipt;
            }
            lead = new CreateLeadRequest
            {
                Name = request.Name.Trim(),
                Email = request.Email.Trim(),
                Phone = request.Phone?.Trim(),
                Language = AppLanguages.Normalise(request.Language),
                Status = "New",
                Source = source,
                JobTitle = request.JobTitle?.Trim(),
                Country = request.Country?.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Company) ? null : $"Company given on the form: {request.Company.Trim()}",
                // Checked just above; a lead created between the two checks is a
                // duplicate the lead list can merge, not a reason to lose the inquiry.
                AllowDuplicate = true,
            };
        }

        var created = await _leads.CreateAsync(form.CreatedByUserId, form.OrganizationId, lead, ct);
        if (!created.IsSuccess)
            return new Error("Lead.CaptureFailed", "That could not be saved. Please check the details and try again.");
        await RecordConsentAsync(form, consent, created.Value.Id, request, language, ct);
        return receipt;
    }

    public async Task<Guid?> AttachInquiryAsync(Guid? organizationId, Guid actingUserId, string email, string source, string summary, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var existing = await _automation.FindOpenDuplicateAsync(actingUserId, organizationId, email, null, ct);
        return existing == null ? null : await RecordInquiryAsync(existing, organizationId, actingUserId, source, summary, ct);
    }

    public async Task<Guid?> AttachEstablishmentInquiryAsync(Guid? organizationId, Guid actingUserId, string name, string? city, string? email, string source, string summary, CancellationToken ct = default)
    {
        var existing = !string.IsNullOrWhiteSpace(city)
            ? await _automation.FindOpenEstablishmentAsync(actingUserId, organizationId, name, city, null, ct)
            : null;
        if (existing == null && !string.IsNullOrWhiteSpace(email))
            existing = await _automation.FindOpenDuplicateAsync(actingUserId, organizationId, email, null, ct);
        return existing == null ? null : await RecordInquiryAsync(existing, organizationId, actingUserId, source, summary, ct);
    }

    private async Task<Guid> RecordInquiryAsync(Lead existing, Guid? organizationId, Guid actingUserId, string source, string summary, CancellationToken ct)
    {
        // An inbound inquiry, not our response to them — so automated: it must not
        // clear the "nobody has replied yet" deadline.
        await _activities.CreateAsync(actingUserId, organizationId, new CreateActivityRequest
        {
            Type = "note",
            Subject = $"New inquiry via {source}",
            Body = summary,
            LeadId = existing.Id,
            IsAutomated = true,
        }, ct);
        await _notifications.CreateAsync(existing.AssignedToUserId ?? existing.UserId, existing.OrganizationId, new CreateNotificationRequest(
            "lead_inquiry",
            "A lead got in touch again",
            $"{existing.Name} sent a new inquiry via {source}.",
            $"/leads/{existing.Id}"), ct);
        return existing.Id;
    }

    public async Task NoteAnotherReferrerAsync(Guid organizationId, Guid actingUserId, Guid leadId, string referral, CancellationToken ct = default)
    {
        var lead = await _leadRepository.GetByIdAsync(leadId, actingUserId, organizationId, ct);
        if (lead == null) return;
        var summary = Clip($"{referral} (the first referrer keeps the credit)", 500);
        // The same referral posted again (the website retrying, the member pressing twice) is written once.
        if (_audit != null && (await _audit.GetAsync(actingUserId, organizationId, RecordTypes.Lead, lead.Id, 200, ct)).Any(e => e.Summary == summary))
            return;
        await _activities.CreateAsync(lead.UserId, organizationId, new CreateActivityRequest
        {
            Type = "note",
            Subject = Clip(referral, 200),
            Body = $"{referral}.\n{lead.Name} was already referred by someone else, who keeps the credit. To give it to this person instead, change \"Referred by\" on this lead.",
            LeadId = lead.Id,
            IsAutomated = true,
        }, ct);
        await AuditAsync(organizationId, lead.UserId, RecordTypes.Lead, lead.Id, lead.Name, summary, ct);
    }

    public async Task<KnownPerson?> RecordReferralOfKnownPersonAsync(Guid organizationId, Guid actingUserId, string email, string referral, CancellationToken ct = default)
    {
        var (convertedLead, member) = await _ops.FindKnownByEmailAsync(organizationId, email, ct);
        // A member who has left (lapsed, cancelled, resigned) and is referred back is a lead again.
        var isMember = member is { Status: "Active" or "Pending" };
        if (!isMember && (member != null || convertedLead == null)) return null;

        var why = isMember ? "They are already a member, so no new lead was made." : "Their lead was already converted, so no new lead was made.";
        if (convertedLead != null)
        {
            await _activities.CreateAsync(convertedLead.UserId, organizationId, new CreateActivityRequest
            {
                Type = "note",
                Subject = Clip(referral, 200),
                Body = $"{referral}, on the website.\n{why}",
                LeadId = convertedLead.Id,
                IsAutomated = true,
            }, ct);
            await AuditAsync(organizationId, convertedLead.UserId, RecordTypes.Lead, convertedLead.Id, convertedLead.Name, $"{referral}, on the website. {why}", ct);
        }
        if (isMember)
            await AuditAsync(organizationId, member!.OwnerUserId, RecordTypes.Member, member.Id, $"{member.FirstName} {member.LastName}".Trim(),
                $"{referral}, on the website. {why}", ct);
        return new KnownPerson(convertedLead?.Id, isMember ? member!.Id : null);
    }

    /// <summary>A line in the record's history, as the website's: nobody on the team wrote it.</summary>
    private async Task AuditAsync(Guid organizationId, Guid ownerUserId, string entityType, Guid entityId, string? label, string summary, CancellationToken ct)
    {
        if (_audit == null) return;
        await _audit.AddAsync(new AuditEvent
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            OwnerUserId = ownerUserId,
            EntityType = entityType,
            EntityId = entityId,
            EntityLabel = string.IsNullOrWhiteSpace(label) ? null : Clip(label.Trim(), 200),
            Action = "updated",
            Summary = Clip(summary, 500),
            ActorUserId = null,
            ActorName = WebsiteActor,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);
    }

    /// <summary>What the workspace's leads are; null for a personal workspace, which takes both.</summary>
    private async Task<string?> LeadKindsOfAsync(Guid? organizationId, CancellationToken ct) =>
        organizationId is Guid org && _organizations != null ? (await _organizations.GetByIdAsync(org, ct))?.LeadKinds : null;

    private static string Summary(PublicCaptureRequest r)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.EstablishmentName)) lines.Add($"Establishment: {r.EstablishmentName.Trim()}");
        if (!string.IsNullOrWhiteSpace(r.City)) lines.Add($"City: {r.City.Trim()}");
        lines.Add($"Name: {r.Name.Trim()}");
        lines.Add($"Email: {r.Email.Trim()}");
        if (!string.IsNullOrWhiteSpace(r.Phone)) lines.Add($"Phone: {r.Phone.Trim()}");
        if (!string.IsNullOrWhiteSpace(r.Company)) lines.Add($"Company: {r.Company.Trim()}");
        if (!string.IsNullOrWhiteSpace(r.JobTitle)) lines.Add($"Job title: {r.JobTitle.Trim()}");
        if (!string.IsNullOrWhiteSpace(r.Country)) lines.Add($"Country: {r.Country.Trim()}");
        return string.Join("\n", lines);
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    public async Task<IReadOnlyList<LeadStatusEventDto>> HistoryAsync(Guid leadId, Guid userId, Guid? organizationId, CancellationToken ct = default)
    {
        var lead = await _leadRepository.GetByIdAsync(leadId, userId, organizationId, ct);
        if (lead == null) return Array.Empty<LeadStatusEventDto>();
        var events = await _ops.GetStatusEventsAsync(leadId, ct);
        return events.Select(e => new LeadStatusEventDto(e.Id, e.FromStatus, e.ToStatus, e.ChangedByUserId, e.ChangedAtUtc)).ToList();
    }

    public async Task<Result<BulkLeadUpdateResult>> BulkUpdateAsync(Guid userId, Guid? organizationId, BulkLeadUpdateRequest request, CancellationToken ct = default)
    {
        // The status is derived from the five-phase pipeline and is read-only by
        // design; setting it here made the badge disagree with the pipeline, and the
        // next pipeline edit silently overwrote it. Refused rather than ignored, so
        // a caller is never told "updated" about a field that did not change.
        if (!string.IsNullOrWhiteSpace(request.Status))
            return new Error("Lead.StatusIsDerived", "A lead's status follows its pipeline and cannot be set in bulk.");
        var source = request.Source?.Trim();
        // Checked before the first lead is touched: Leads.Source is nvarchar(64), and
        // a longer value used to fail mid-batch with some leads already saved.
        if (source is { Length: > 64 })
            return new Error("Lead.SourceTooLong", "A source can be at most 64 characters.");

        // The new owner must be in this workspace (in a personal one, only you), or a
        // bulk edit could hand leads to anyone with an account.
        if (request.AssignedToUserId is Guid owner)
        {
            var mayOwn = organizationId is Guid org
                ? _organizations == null || await _organizations.GetMemberRoleAsync(owner, org, ct) != null
                : owner == userId;
            if (!mayOwn)
                return new Error("Lead.OwnerNotMember", "The new owner is not a member of this workspace.");
        }
        if (!request.ClearQueue && request.QueueId is Guid queueId && !await IsQueueAsync(queueId, organizationId, ct))
            return DomainErrors.Link.QueueNotFound;

        var updated = 0;
        var missing = 0;
        var handedOver = new List<(Guid Id, string Name)>();
        foreach (var id in request.Ids.Distinct())
        {
            var lead = await _leadRepository.GetByIdAsync(id, userId, organizationId, ct);
            if (lead == null || lead.IsConverted)
            {
                missing++;
                continue;
            }
            var ownerBefore = lead.AssignedToUserId;
            if (!string.IsNullOrWhiteSpace(source)) lead.Source = source;
            if (request.ClearQueue) lead.QueueId = null;
            else if (request.QueueId != null) lead.QueueId = request.QueueId;
            lead.UpdatedAtUtc = DateTime.UtcNow;
            lead.UpdatedByUserId = userId;
            await _automation.RescoreAsync(lead, ct);
            // The general update does not take the owner (a stale copy would undo a
            // concurrent assignment), so the owner goes through AssignAsync.
            bool saved;
            try
            {
                saved = await _leadRepository.UpdateAsync(lead, userId, organizationId, ct) != null;
            }
            catch (ConcurrencyConflictException)
            {
                // Saved by someone else in the moment between this read and this write
                // (see IVersioned): counted as not updated, and the rest still are.
                saved = false;
            }
            if (saved && request.AssignedToUserId is Guid newOwner)
            {
                saved = await _leadRepository.AssignAsync(id, userId, organizationId, newOwner, ct) != null;
                if (saved && newOwner != ownerBefore) handedOver.Add((lead.Id, lead.Name));
            }
            if (saved) updated++;
            else missing++;
        }
        // One line for every lead handed to the new owner, not one each.
        if (_collaboration != null && request.AssignedToUserId is Guid givenTo && handedOver.Count > 0)
            await _collaboration.RecordsAssignedAsync(RecordTypes.Lead, givenTo, organizationId, handedOver, userId, ct);
        return new BulkLeadUpdateResult(updated, missing);
    }

    public async Task<ConversionReportDto> ConversionReportAsync(Guid? organizationId, CancellationToken ct = default)
    {
        var leads = await _ops.LeadsForReportAsync(organizationId, ct);
        return new ConversionReportDto(
            Slice(leads, l => string.IsNullOrWhiteSpace(l.Source) ? "Unknown" : l.Source!.Trim()),
            Slice(leads, l => l.AssignedToUserId?.ToString() ?? "Unassigned"));
    }

    public Task<int> RescoreOpenLeadsAsync(CancellationToken ct = default) =>
        _ops.RescoreOpenLeadsAsync(DateTime.UtcNow, ct);

    public async Task NotifyOverdueAsync(CancellationToken ct = default)
    {
        var due = await _ops.OverdueFirstResponseAsync(DateTime.UtcNow, 100, ct);
        foreach (var lead in due)
        {
            var recipient = lead.AssignedToUserId ?? lead.UserId;
            // The job looks across workspaces; the notice is written in the lead's own.
            using var acting = _tenant?.ActFor(lead.OrganizationId, recipient);
            lead.SlaBreached = true;
            lead.SlaNotifiedAtUtc = DateTime.UtcNow;
            try
            {
                await _ops.SaveLeadAsync(lead, ct);
            }
            catch (ConcurrencyConflictException)
            {
                // Saved by someone else since it was read, most likely the call that
                // answered it: the next run sees whether it is still late. Thrown on, it
                // stopped this run for every lead after it.
                continue;
            }
            await _notifications.CreateAsync(recipient, lead.OrganizationId, new CreateNotificationRequest(
                "lead_sla",
                "First response is late",
                $"{lead.Name} has had no call or email since {lead.CreatedAtUtc:u}.",
                $"/leads/{lead.Id}",
                SourceKey: $"lead-sla:{lead.Id}"), ct);
        }
    }

    public async Task<bool> RecordEmailOpenAsync(Guid leadId, CancellationToken ct = default) =>
        await _ops.IncrementEmailOpensAsync(leadId, ct) > 0;

    private static IReadOnlyList<ConversionSliceDto> Slice(IReadOnlyList<Lead> leads, Func<Lead, string> key)
    {
        return leads.GroupBy(key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var list = g.ToList();
                // "Qualified" means met and still interested: Contract Pending or later
                // in the agreed stages. It used to look for "qualif" in the status,
                // which no current status contains — so Qualified always equalled
                // Converted, and "Unqualified" would have matched.
                var qualified = list.Count(l => l.IsConverted || LeadStatusVocabulary.ReachedStage(l.Status, "Contract Pending"));
                var converted = list.Count(l => l.IsConverted);
                var responses = list.Where(l => l.FirstResponseAtUtc != null)
                    .Select(l => (l.FirstResponseAtUtc!.Value - l.CreatedAtUtc).TotalHours)
                    .ToList();
                var conversions = list.Where(l => l.IsConverted && l.ConvertedAtUtc != null)
                    .Select(l => (l.ConvertedAtUtc!.Value - l.CreatedAtUtc).TotalHours)
                    .ToList();
                return new ConversionSliceDto(
                    g.Key,
                    list.Count,
                    qualified,
                    converted,
                    list.Count == 0 ? 0 : Math.Round(converted / (double)list.Count, 3),
                    responses.Count == 0 ? null : Math.Round(responses.Average(), 1),
                    conversions.Count == 0 ? null : Math.Round(conversions.Average(), 1));
            })
            .OrderByDescending(s => s.Created)
            .ToList();
    }

    private static ScoringRuleDto ToDto(LeadScoringRule r) =>
        new(r.Id, r.Field, r.MatchValue, r.Points, r.IsActive);

    private static AssignmentRuleDto ToDto(LeadAssignmentRule r) =>
        new(r.Id, r.Name, r.Kind, r.Priority, r.SourceMatch, r.TerritoryId, r.QueueId, LeadAutomation.ParseIds(r.MemberUserIds), r.IsActive);

    private static CaptureFormDto ToForm(LeadCaptureForm f) =>
        new(f.Id, f.Name, f.PublicToken, f.IsActive, f.SuccessMessage, $"/capture/{f.PublicToken}");
}
