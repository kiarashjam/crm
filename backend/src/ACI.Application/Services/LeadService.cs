using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace ACI.Application.Services;

/// <summary>
/// Service for managing leads in the CRM system.
/// </summary>
public class LeadService : ILeadService
{
    private readonly ILeadRepository _repository;
    private readonly ICompanyRepository _companyRepository;
    private readonly IContactRepository _contactRepository;
    private readonly IDealRepository _dealRepository;
    private readonly ILeadAutomation _automation;
    private readonly IWorkspaceRecords _records;
    private readonly ILeadStatusSync _statusSync;
    private readonly IAutomationEngine? _automations;
    private readonly IOutboundWebhookPublisher? _webhooks;
    private readonly IContactRelationshipRepository? _relationships;
    private readonly IClubHouseholds? _households;
    private readonly IOrganizationRepository? _organizations;
    private readonly IDealStageRepository? _stages;
    private readonly IPipelineRepository? _pipelines;
    private readonly ICollaborationNotifier? _notifier;
    private readonly ILogger<LeadService> _logger;

    private readonly IReferralHandoffSync? _referralSync;

    public LeadService(
        ILeadRepository repository, 
        ICompanyRepository companyRepository, 
        IContactRepository contactRepository, 
        IDealRepository dealRepository,
        ILeadAutomation automation,
        IWorkspaceRecords records,
        ILeadStatusSync statusSync,
        ILogger<LeadService> logger,
        IAutomationEngine? automations = null,
        IOutboundWebhookPublisher? webhooks = null,
        IContactRelationshipRepository? relationships = null,
        IOrganizationRepository? organizations = null,
        IDealStageRepository? stages = null,
        ICollaborationNotifier? notifier = null,
        IClubHouseholds? households = null,
        IPipelineRepository? pipelines = null,
        IReferralHandoffSync? referralSync = null)
    {
        _referralSync = referralSync;
        _households = households;
        _pipelines = pipelines;
        _repository = repository;
        _companyRepository = companyRepository;
        _contactRepository = contactRepository;
        _dealRepository = dealRepository;
        _automation = automation;
        _records = records;
        _statusSync = statusSync;
        _logger = logger;
        _automations = automations;
        _webhooks = webhooks;
        _relationships = relationships;
        _organizations = organizations;
        _stages = stages;
        _notifier = notifier;
    }

    /// <inheritdoc />
    public async Task<PagedResult<LeadDto>> GetLeadsPagedAsync(
        Guid userId,
        Guid? organizationId,
        int page = 1,
        int pageSize = 20,
        LeadQueryOptions? options = null,
        CancellationToken ct = default)
    {
        _logger.LogDebug(
            "Getting paged leads for user {UserId}, organization {OrganizationId}, page {Page}, pageSize {PageSize}",
            userId, organizationId, page, pageSize);

        var skip = (page - 1) * pageSize;
        var (items, totalCount) = await _repository.GetPagedAsync(userId, organizationId, skip, pageSize, options, ct);

        var dtos = await MapWithRelationshipsAsync(items, userId, organizationId, ct);

        _logger.LogInformation(
            "Retrieved {Count} of {Total} leads for user {UserId} (page {Page})",
            items.Count, totalCount, userId, page);

        return PagedResult<LeadDto>.Create(dtos, totalCount, page, pageSize);
    }

    /// <inheritdoc />
    public async Task<LeadStatsDto> GetStatsAsync(Guid userId, Guid? organizationId, CancellationToken ct = default) =>
        await _repository.GetStatsAsync(userId, organizationId, ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<LeadDto>> GetLeadsAsync(
        Guid userId, 
        Guid? organizationId, 
        CancellationToken ct = default)
    {
        _logger.LogDebug(
            "Getting leads for user {UserId}, organization {OrganizationId}",
            userId, organizationId);

        var list = await _repository.GetByUserIdAsync(userId, organizationId, ct);
        
        _logger.LogInformation(
            "Retrieved {Count} leads for user {UserId}",
            list.Count, userId);

        return await MapWithRelationshipsAsync(list, userId, organizationId, ct);
    }

    /// <inheritdoc />
    public async Task<(IReadOnlyList<LeadDto> Items, bool More)> GetOpenWorkAsync(
        Guid userId, Guid? organizationId, bool mineOnly, int take, CancellationToken ct = default)
    {
        // One more than asked for says whether the list was cut short.
        var leads = await _repository.GetOpenAsync(userId, organizationId, mineOnly, take + 1, ct);
        var items = await MapWithRelationshipsAsync(leads.Take(take).ToList(), userId, organizationId, ct);
        return (items, leads.Count > take);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LeadDto>> SearchAsync(
        Guid userId, 
        Guid? organizationId, 
        string query, 
        CancellationToken ct = default,
        int? take = null)
    {
        _logger.LogDebug(
            "Searching leads for user {UserId} with query '{Query}'",
            userId, query);

        var trimmed = query.Trim();
        var list = take is > 0
            ? await _repository.SearchAsync(userId, organizationId, trimmed, ct, take)
            : await _repository.SearchAsync(userId, organizationId, trimmed, ct);

        _logger.LogInformation(
            "Search returned {Count} leads for query '{Query}'",
            list.Count, query);

        return await MapWithRelationshipsAsync(list, userId, organizationId, ct);
    }

    /// <inheritdoc />
    public async Task<Result<LeadDto>> GetByIdAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        CancellationToken ct = default)
    {
        _logger.LogDebug(
            "Getting lead {LeadId} for user {UserId}",
            id, userId);

        var entity = await _repository.GetByIdAsync(id, userId, organizationId, ct);
        
        if (entity == null)
        {
            _logger.LogWarning(
                "Lead {LeadId} not found for user {UserId}",
                id, userId);
            return DomainErrors.Lead.NotFound;
        }

        return Map(entity);
    }

    /// <inheritdoc />
    public async Task<Result<LeadDto>> CreateAsync(
        Guid userId, 
        Guid? organizationId, 
        CreateLeadRequest request, 
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Creating lead with email {Email} for user {UserId}",
            request.Email, userId);

        var drafted = await DraftAsync(userId, organizationId, request, save: true, ct);
        if (drafted.IsFailure) return drafted.Error;
        var entity = await _repository.AddAsync(drafted.Value, ct);
        await _automation.RecordStatusAsync(entity, null, entity.Status, userId, ct);
        await _contactRepository.EnsurePersonContactAsync(entity, ct);
        // A new lead has an owner only when routing gave it one: the rep it went to hears
        // so, rather than finding it later. An imported row is not new work arriving.
        if (_notifier != null && !request.IsImport)
            await _notifier.RecordAssignedAsync(RecordTypes.Lead, entity.Id, entity.Name, organizationId, entity.AssignedToUserId, userId, "lead routing", ct);

        _logger.LogInformation(
            "Lead {LeadId} created successfully for user {UserId}",
            entity.Id, userId);

        if (_automations != null && RunsRules(request))
            await _automations.DispatchAsync(AutomationCatalog.LeadCreated, Created(entity, userId, request), ct);
        if (_webhooks != null && !request.IsImport)
            await _webhooks.QueueAsync(organizationId, "lead.created", new { entity.Id, entity.Name, entity.Email }, ct);

        return Map(entity);
    }

    /// <inheritdoc />
    public async Task<Result<Foreseen>> ForeseeCreateAsync(Guid userId, Guid? organizationId, CreateLeadRequest request, CancellationToken ct = default)
    {
        var drafted = await DraftAsync(userId, organizationId, request, save: false, ct);
        if (drafted.IsFailure) return drafted.Error;
        var lead = drafted.Value;
        return new Foreseen(lead, null, lead.Status)
        {
            Events = RunsRules(request) ? [(AutomationCatalog.LeadCreated, Created(lead, userId, request))] : [],
            Tells = request.IsImport ? null : lead.AssignedToUserId,
            Posted = !request.IsImport,
        };
    }

    /// <summary>
    /// An import is not a new lead arriving: its rows do not set off the workspace's welcome
    /// emails and sequences unless the person importing asked for that, and they are not
    /// announced to integrations one webhook per row.
    /// </summary>
    private static bool RunsRules(CreateLeadRequest request) => !request.IsImport || request.RunAutomations;

    private static AutomationEvent Created(Lead lead, Guid userId, CreateLeadRequest request) => new(
        lead.OrganizationId, userId, lead.Id.ToString(), lead.Name, LeadId: lead.Id, Email: LeadKindRules.EmailOf(lead) ?? "", AssigneeId: lead.AssignedToUserId,
        FromImport: request.IsImport);

    /// <summary>The lead as it is to be saved, or why it may not be. Not saving, it makes no company and uses up nobody's turn either.</summary>
    private async Task<Result<Lead>> DraftAsync(Guid userId, Guid? organizationId, CreateLeadRequest request, bool save, CancellationToken ct)
    {
        // A person or an establishment, as the workspace takes (LeadKindRules): a club's
        // workspace takes people only, from here as from every other way in.
        var kindResult = LeadKindRules.Resolve(request.Kind, await WorkspaceLeadKindsAsync(organizationId, ct));
        if (kindResult.IsFailure) return kindResult.Error;
        var kind = kindResult.Value;
        var establishment = kind == LeadKinds.Establishment;

        // Validate required fields
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            _logger.LogWarning("Lead creation failed: Name is required");
            return DomainErrors.Lead.NameRequired;
        }

        // A person is reached by email; an establishment may have none yet.
        if (string.IsNullOrWhiteSpace(request.Email) && !establishment)
        {
            _logger.LogWarning("Lead creation failed: Email is required");
            return DomainErrors.Lead.EmailRequired;
        }

        // Validate email format
        if (!string.IsNullOrWhiteSpace(request.Email) && !ValidationHelper.IsValidEmail(request.Email))
        {
            _logger.LogWarning("Lead creation failed: Invalid email format");
            return DomainErrors.Lead.EmailInvalid;
        }
        if (establishment && LeadKindRules.CheckEstablishment(request.EstablishmentType, request.Website, request.ContactPersonEmail, request.Seats) is { } badEstablishment)
            return badEstablishment;
        // One of the languages Cadence writes in, or none for the workspace's.
        if (!AppLanguages.IsValidChoice(request.Language))
            return DomainErrors.Lead.LanguageInvalid;

        var links = await _records.CheckLinksAsync(userId, organizationId, new RecordLinks
        {
            CompanyId = request.CompanyId,
            LeadSourceId = request.LeadSourceId,
            LeadStatusId = request.LeadStatusId,
        }, ct);
        if (links.IsFailure) return links.Error;

        if (!request.AllowDuplicate)
        {
            var duplicate = await _automation.FindOpenDuplicateAsync(userId, organizationId, request.Email ?? "", null, ct);
            if (duplicate != null)
            {
                return new Error(
                    "Lead.Duplicate",
                    $"An open lead with this email already exists ({duplicate.Name}).");
            }
            // The same place entered twice: the same name in the same city.
            if (establishment && !string.IsNullOrWhiteSpace(request.City)
                && await _automation.FindOpenEstablishmentAsync(userId, organizationId, request.Name, request.City, null, ct) is { } same)
            {
                return new Error("Lead.Duplicate", $"An open lead for {same.Name} in {same.City} already exists.");
            }
        }

        if (request.ReferredByContactId is Guid referrerId)
        {
            var referrer = await CheckReferrerAsync(referrerId, null, userId, organizationId, ct);
            if (referrer.IsFailure) return referrer.Error;
        }

        var entity = new Lead
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Name = request.Name.Trim(),
            Email = request.Email?.Trim() ?? "",
            Phone = request.Phone?.Trim(),
            Language = AppLanguages.Normalise(request.Language),
            CompanyId = request.CompanyId,
            Source = request.Source?.Trim(),
            Status = request.Status?.Trim() ?? "New",
            LeadSourceId = request.LeadSourceId,
            LeadStatusId = request.LeadStatusId,
            LeadScore = request.LeadScore,
            ScoreIsManual = request.LeadScore.HasValue,
            LastContactedAt = request.LastContactedAt,
            Description = request.Description?.Trim(),
            LifecycleStage = request.LifecycleStage?.Trim(),
            JobTitle = request.JobTitle?.Trim(),
            Country = request.Country?.Trim(),
            Industry = request.Industry?.Trim(),
            CompanySize = request.CompanySize?.Trim(),
            ReferredByContactId = request.ReferredByContactId,
            PipelineState = request.PipelineState,
            CreatedAtUtc = DateTime.UtcNow,
            Kind = kind,
        };
        if (establishment)
        {
            entity.EstablishmentType = LeadKindRules.Type(request.EstablishmentType);
            entity.AddressLine = Blank(request.AddressLine);
            entity.PostalCode = Blank(request.PostalCode);
            entity.City = Blank(request.City);
            entity.Website = Blank(request.Website);
            entity.Seats = request.Seats;
            entity.ContactPersonName = Blank(request.ContactPersonName);
            entity.ContactPersonRole = Blank(request.ContactPersonRole);
            entity.ContactPersonEmail = Blank(request.ContactPersonEmail);
            entity.ContactPersonPhone = Blank(request.ContactPersonPhone);
            // The establishment is a company of the workspace's: found by its name, or made
            // with its address, website and type. Before the automations, which would
            // otherwise make one from the email's domain.
            await EnsureEstablishmentCompanyAsync(entity, userId, organizationId, save, ct);
        }

        // A lead that arrives with recorded work (an API caller, a migration) takes
        // the status that work implies, before routing and scoring read it.
        if (!string.IsNullOrWhiteSpace(entity.PipelineState))
            await _statusSync.SettleAsync(entity, ct);

        await (save ? _automation.PrepareNewAsync(entity, ct) : _automation.PrepareUnsavedAsync(entity, ct));
        // An imported row is someone the workspace already knows, not an inquiry
        // waiting for an answer, so no first-response clock starts for it.
        if (request.IsImport)
            entity.FirstResponseDueAtUtc = null;
        // Already worked when it arrives: its status is past "New", or a contact date
        // came with it. That is a first response, as it is when an edit does the same
        // (see UpdateAsync); without it, a lead created as "Contacted" was reported
        // late hours after somebody had spoken to them.
        if (!string.Equals(entity.Status.Trim(), "New", StringComparison.OrdinalIgnoreCase) || entity.LastContactedAt.HasValue)
        {
            entity.FirstResponseAtUtc = entity.CreatedAtUtc;
            entity.SlaBreached = false;
        }
        return entity;
    }

    /// <inheritdoc />
    public async Task<Result<LeadDto>> UpdateAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        UpdateLeadRequest request, 
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Updating lead {LeadId} for user {UserId}",
            id, userId);

        var existing = await _repository.GetByIdAsync(id, userId, organizationId, ct);
        
        if (existing == null)
        {
            _logger.LogWarning(
                "Lead update failed: Lead {LeadId} not found",
                id);
            return DomainErrors.Lead.NotFound;
        }

        if (existing.IsConverted)
        {
            // The phases stay open on a converted lead: a signature or a deposit is often
            // recorded after the conversion, and a date typed wrong has to be put right.
            // Everything else about the person now lives on the contact and the deal.
            if (request.ChangesOnlyThePipeline())
                return await UpdateConvertedPipelineAsync(existing, userId, organizationId, request, ct);

            _logger.LogWarning(
                "Lead update failed: Lead {LeadId} is already converted",
                id);
            return DomainErrors.Lead.AlreadyConverted;
        }

        var previousStatus = existing.Status;
        var edited = await EditAsync(existing, userId, organizationId, request, save: true, ct);
        if (edited.IsFailure) return edited.Error;

        Lead? updated;
        try
        {
            updated = await _repository.UpdateAsync(existing, userId, organizationId, ct);
        }
        catch (ConcurrencyConflictException)
        {
            // Saved by someone else between this request reading the lead and writing it.
            return DomainErrors.Lead.Changed;
        }
        
        if (updated == null)
        {
            _logger.LogError(
                "Lead update failed unexpectedly for lead {LeadId}",
                id);
            return DomainErrors.General.ServerError;
        }

        await _contactRepository.EnsurePersonContactAsync(updated, ct);
        if (!string.Equals(previousStatus, updated.Status, StringComparison.Ordinal))
            await _statusSync.AnnounceAsync(updated, previousStatus, userId, userId, edited.Value, ct,
                runAutomations: !request.IsImport || request.RunAutomations, fromImport: request.IsImport);

        _logger.LogInformation(
            "Lead {LeadId} updated successfully",
            id);

        return Map(updated);
    }

    /// <inheritdoc />
    public async Task<Result<Foreseen>> ForeseeUpdateAsync(Guid id, Guid userId, Guid? organizationId, UpdateLeadRequest request, CancellationToken ct = default)
    {
        var lead = await _repository.GetByIdAsync(id, userId, organizationId, ct);
        if (lead == null) return DomainErrors.Lead.NotFound;
        var before = lead.Status;
        Result edited = !lead.IsConverted ? await EditAsync(lead, userId, organizationId, request, save: false, ct)
            : request.ChangesOnlyThePipeline() ? EditConverted(lead, userId, request)
            : DomainErrors.Lead.AlreadyConverted;
        if (edited.IsFailure) return edited.Error;
        var moves = !string.Equals(before, lead.Status, StringComparison.Ordinal) && (!request.IsImport || request.RunAutomations);
        return new Foreseen(lead, before, lead.Status)
        {
            Events = moves ? [(AutomationCatalog.LeadStatusChanged, LeadStatusSync.Moved(lead, before, userId, request.IsImport))] : [],
        };
    }

    /// <summary>
    /// Makes the edit on the lead given, or says why it may not be made; what the pipeline did to
    /// the status, when one was sent. The lead is not saved here, and not saving, no company is made
    /// for it either.
    /// </summary>
    private async Task<Result<LeadStatusDerivation.Plan?>> EditAsync(Lead existing, Guid userId, Guid? organizationId, UpdateLeadRequest request, bool save, CancellationToken ct)
    {
        // Made from an older read: the edit dialogs send back every field they showed, so
        // saving would put back whatever someone (or the pipeline, or a job) has changed
        // since. See UpdateLeadRequest.Version.
        if (request.Version is Guid readVersion && readVersion != existing.Version)
            return DomainErrors.Lead.Changed;

        // What it is after this edit: a change of kind is one the workspace takes.
        var kind = existing.Kind;
        if (request.Kind != null)
        {
            var resolved = LeadKindRules.Resolve(request.Kind, await WorkspaceLeadKindsAsync(organizationId, ct));
            if (resolved.IsFailure) return resolved.Error;
            kind = resolved.Value;
        }
        var establishment = kind == LeadKinds.Establishment;

        // Validate email format if provided. An establishment's may be taken off (sent
        // empty); a person always has one.
        var emailAfter = request.Email != null ? request.Email.Trim() : existing.Email;
        if (request.Email != null && request.Email.Trim().Length > 0 && !ValidationHelper.IsValidEmail(request.Email))
        {
            _logger.LogWarning("Lead update failed: Invalid email format");
            return DomainErrors.Lead.EmailInvalid;
        }
        if (!establishment && string.IsNullOrWhiteSpace(emailAfter))
            return request.Email != null ? DomainErrors.Lead.EmailInvalid : DomainErrors.Lead.EmailRequired;
        // Whatever of the establishment's fields is sent is checked, as it is saved below.
        if (LeadKindRules.CheckEstablishment(request.EstablishmentType, request.Website, request.ContactPersonEmail, request.Seats) is { } badEstablishment)
            return badEstablishment;
        if (!AppLanguages.IsValidChoice(request.Language))
            return DomainErrors.Lead.LanguageInvalid;

        var links = await _records.CheckLinksAsync(userId, organizationId, new RecordLinks
        {
            CompanyId = request.CompanyId != existing.CompanyId ? request.CompanyId : null,
            LeadSourceId = request.LeadSourceId != existing.LeadSourceId ? request.LeadSourceId : null,
            LeadStatusId = request.LeadStatusId != existing.LeadStatusId ? request.LeadStatusId : null,
        }, ct);
        if (links.IsFailure) return links.Error;

        if (request.Email != null && !request.Email.Trim().Equals(existing.Email, StringComparison.OrdinalIgnoreCase))
        {
            var duplicate = await _automation.FindOpenDuplicateAsync(userId, organizationId, request.Email, existing.Id, ct);
            if (duplicate != null)
                return new Error("Lead.Duplicate", $"An open lead with this email already exists ({duplicate.Name}).");
        }

        var (previousStatus, previousSource) = (existing.Status, existing.Source);
        static bool IsOther(string? before, string? after) => !string.Equals(before?.Trim(), after?.Trim(), StringComparison.OrdinalIgnoreCase);

        // Apply partial updates. A field sent as null is taken off; one left out is kept.
        // Only "left out" used to be possible, so choosing "No company" logged "Company
        // cleared" while the company, and its score points, stayed.
        if (request.Name != null) existing.Name = request.Name.Trim();
        if (request.Email != null) existing.Email = request.Email.Trim();
        existing.Kind = kind;
        // The establishment's own fields: a value sets it, null takes it off, left out keeps it.
        void Apply(string? value, string name, Action<string?> set)
        {
            if (value != null) set(Blank(value));
            else if (request.Clears(name)) set(null);
        }
        Apply(request.EstablishmentType, nameof(request.EstablishmentType), v => existing.EstablishmentType = LeadKindRules.Type(v));
        Apply(request.AddressLine, nameof(request.AddressLine), v => existing.AddressLine = v);
        Apply(request.PostalCode, nameof(request.PostalCode), v => existing.PostalCode = v);
        Apply(request.City, nameof(request.City), v => existing.City = v);
        Apply(request.Website, nameof(request.Website), v => existing.Website = v);
        Apply(request.ContactPersonName, nameof(request.ContactPersonName), v => existing.ContactPersonName = v);
        Apply(request.ContactPersonRole, nameof(request.ContactPersonRole), v => existing.ContactPersonRole = v);
        Apply(request.ContactPersonEmail, nameof(request.ContactPersonEmail), v => existing.ContactPersonEmail = v);
        Apply(request.ContactPersonPhone, nameof(request.ContactPersonPhone), v => existing.ContactPersonPhone = v);
        if (request.Seats.HasValue) existing.Seats = request.Seats;
        else if (request.Clears(nameof(request.Seats))) existing.Seats = null;
        if (request.Phone != null) existing.Phone = request.Phone.Trim();
        else if (request.Clears(nameof(request.Phone))) existing.Phone = null;
        // Empty, as null, takes it off: they follow the workspace's language again.
        if (request.Language != null) existing.Language = AppLanguages.Normalise(request.Language);
        else if (request.Clears(nameof(request.Language))) existing.Language = null;
        if (request.CompanyId != null) existing.CompanyId = request.CompanyId;
        else if (request.Clears(nameof(request.CompanyId))) existing.CompanyId = null;
        if (request.Source != null) existing.Source = request.Source.Trim();
        if (request.Status != null) existing.Status = request.Status.Trim();
        // A source or a status sent by its name alone does not keep the id of the one before.
        if (request.LeadSourceId.HasValue) existing.LeadSourceId = request.LeadSourceId;
        else if (IsOther(previousSource, existing.Source)) existing.LeadSourceId = null;
        if (request.LeadStatusId.HasValue) existing.LeadStatusId = request.LeadStatusId;
        else if (IsOther(previousStatus, existing.Status)) existing.LeadStatusId = null;
        // A score only becomes manual when someone actually changes it. Both edit
        // dialogs pre-fill the current automatic score and send it back with every
        // save, so fixing a typo in a phone number used to freeze that lead's score
        // for good — no later rescore, no email-open points, nothing to undo it.
        if (request.LeadScore.HasValue && request.LeadScore != existing.LeadScore)
        {
            existing.LeadScore = request.LeadScore;
            existing.ScoreIsManual = true;
        }
        if (request.LastContactedAt.HasValue) existing.LastContactedAt = request.LastContactedAt;
        if (request.Description != null) existing.Description = request.Description.Trim();
        else if (request.Clears(nameof(request.Description))) existing.Description = null;
        if (request.LifecycleStage != null) existing.LifecycleStage = request.LifecycleStage.Trim();
        else if (request.Clears(nameof(request.LifecycleStage))) existing.LifecycleStage = null;
        if (request.PipelineState != null)
        {
            var merged = MergedPipeline(existing.PipelineState, request.PipelineState);
            if (merged.IsFailure) return merged.Error;
            existing.PipelineState = merged.Value;
        }
        if (request.JobTitle != null) existing.JobTitle = request.JobTitle.Trim();
        else if (request.Clears(nameof(request.JobTitle))) existing.JobTitle = null;
        if (request.Country != null) existing.Country = request.Country.Trim();
        else if (request.Clears(nameof(request.Country))) existing.Country = null;
        if (request.Industry != null) existing.Industry = request.Industry.Trim();
        else if (request.Clears(nameof(request.Industry))) existing.Industry = null;
        if (request.CompanySize != null) existing.CompanySize = request.CompanySize.Trim();
        else if (request.Clears(nameof(request.CompanySize))) existing.CompanySize = null;

        // The pipeline decides the status, here rather than in the browser, so the
        // answer is the same whoever sends the pipeline. A status sent alongside it is
        // the starting point: when the pipeline implies another, the pipeline wins,
        // unless that status is parked (do not contact) or one the rule does not know.
        // A save without a pipeline leaves the status as sent.
        LeadStatusDerivation.Plan? plan = null;
        if (request.PipelineState != null)
            plan = await _statusSync.SettleAsync(existing, ct);

        // Someone has worked this lead: its status left "New" (the pipeline moves it
        // when outreach is logged), or a contact date was recorded. Either one is a
        // first response. Only call/meeting/email activities used to count, so a
        // lead moved along through the pipeline still raised "First response is
        // late" hours after it was called.
        var worked = IsOther("New", existing.Status) && IsOther(previousStatus, existing.Status);
        if (existing.FirstResponseAtUtc == null && (worked || request.LastContactedAt.HasValue))
        {
            existing.FirstResponseAtUtc = DateTime.UtcNow;
            existing.SlaBreached = false;
        }

        if (!existing.ScoreIsManual)
            await _automation.RescoreAsync(existing, ct);

        existing.UpdatedAtUtc = DateTime.UtcNow;
        existing.UpdatedByUserId = userId;
        // Now an establishment with no company of its own (made a person first, or before
        // kinds were): it gets the company it is, as a new one does.
        if (establishment) await EnsureEstablishmentCompanyAsync(existing, userId, organizationId, save, ct);
        return Result.Success(plan);
    }

    /// <summary>
    /// The pipeline after an edit: the steps the edit changed, merged into the pipeline as it
    /// is now, so a step someone else recorded meanwhile (an e-signed contract, a colleague)
    /// is kept. An empty edit clears the whole pipeline, as it always did.
    /// </summary>
    private static Result<string?> MergedPipeline(string? stored, string sent)
    {
        if (string.IsNullOrWhiteSpace(sent)) return Result.Success<string?>(null);
        var merged = PipelineStatePatch.Apply(stored, sent);
        return merged.IsFailure ? merged.Error : Result.Success<string?>(merged.Value);
    }

    /// <summary>
    /// Saves the phases of a converted lead, and nothing else of it. Its status is not
    /// settled (a converted lead's status is left alone, see <see cref="LeadStatusDerivation"/>),
    /// its score is not counted again, and its person contact is not looked for: that would
    /// point the lead back at the contact made from it, away from the one it was converted to.
    /// </summary>
    private async Task<Result<LeadDto>> UpdateConvertedPipelineAsync(
        Lead lead, Guid userId, Guid? organizationId, UpdateLeadRequest request, CancellationToken ct)
    {
        var edited = EditConverted(lead, userId, request);
        if (edited.IsFailure) return edited.Error;

        Lead? updated;
        try
        {
            updated = await _repository.UpdateAsync(lead, userId, organizationId, ct);
        }
        catch (ConcurrencyConflictException)
        {
            return DomainErrors.Lead.Changed;
        }
        if (updated == null) return DomainErrors.Lead.NotFound;

        _logger.LogInformation("Phases of converted lead {LeadId} updated", lead.Id);
        return Map(updated);
    }

    private static Result EditConverted(Lead lead, Guid userId, UpdateLeadRequest request)
    {
        if (request.Version is Guid readVersion && readVersion != lead.Version)
            return DomainErrors.Lead.Changed;

        var merged = MergedPipeline(lead.PipelineState, request.PipelineState!);
        if (merged.IsFailure) return merged.Error;
        lead.PipelineState = merged.Value;
        lead.UpdatedAtUtc = DateTime.UtcNow;
        lead.UpdatedByUserId = userId;
        return Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result<LeadDto>> AssignAsync(
        Guid id,
        Guid userId,
        Guid? organizationId,
        Guid? assignedToUserId,
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Assigning lead {LeadId} to user {AssignedToUserId} (requested by {UserId})",
            id, assignedToUserId, userId);

        // In a workspace, a member; in a personal one, only you. Any account could be
        // made the owner, and then got the lead's SLA alerts and new inquiries.
        var links = await _records.CheckLinksAsync(userId, organizationId, new RecordLinks { AssigneeId = assignedToUserId }, ct);
        if (links.IsFailure) return links.Error;

        var ownerBefore = (await _repository.GetByIdAsync(id, userId, organizationId, ct))?.AssignedToUserId;
        var updated = await _repository.AssignAsync(id, userId, organizationId, assignedToUserId, ct);

        if (updated == null)
        {
            _logger.LogWarning("Lead assignment failed: Lead {LeadId} not found", id);
            return DomainErrors.Lead.NotFound;
        }
        if (_notifier != null && updated.AssignedToUserId != ownerBefore)
            await _notifier.RecordAssignedAsync(RecordTypes.Lead, updated.Id, updated.Name, organizationId, updated.AssignedToUserId, userId, null, ct);

        return Map(updated);
    }

    /// <inheritdoc />
    public async Task<Result<LeadDto>> SetReferralAsync(
        Guid id,
        Guid userId,
        Guid? organizationId,
        Guid? contactId,
        CancellationToken ct = default)
    {
        var lead = await _repository.GetByIdAsync(id, userId, organizationId, ct);
        if (lead == null) return DomainErrors.Lead.NotFound;
        // Who referred a lead stays true after it converts, so this is allowed on a converted lead.
        if (contactId is Guid referrerId)
        {
            var referrer = await CheckReferrerAsync(referrerId, lead, userId, organizationId, ct);
            if (referrer.IsFailure) return referrer.Error;
        }

        var updated = await _repository.SetReferralAsync(id, userId, organizationId, contactId, ct);
        if (updated == null) return DomainErrors.Lead.NotFound;
        _logger.LogInformation("Lead {LeadId} referral set to {ContactId}", id, contactId);
        // Someone already welcomed on the portal: it hears who referred them, and credits that member.
        if (contactId != null && organizationId is Guid org && _referralSync != null)
            await _referralSync.LeadReferrerChangedAsync(org, id, ct);
        return Map(updated);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<LeadDto>>> GetReferredByContactAsync(
        Guid contactId,
        Guid userId,
        Guid? organizationId,
        CancellationToken ct = default)
    {
        var contact = await _contactRepository.GetByIdAsync(contactId, userId, organizationId, ct);
        if (contact == null) return Result.Failure<IReadOnlyList<LeadDto>>(DomainErrors.Contact.NotFound);
        var leads = await _repository.GetReferredByAsync(contactId, userId, organizationId, ct);
        return Result.Success<IReadOnlyList<LeadDto>>(leads.Select(Map).ToList());
    }

    /// <summary>
    /// A referrer has to be a contact this workspace can see, still active, and not the
    /// contact this same lead became: a lead cannot refer itself.
    /// </summary>
    /// <inheritdoc />
    public async Task<Guid?> ReferrerContactAsync(Guid userId, Guid organizationId, string? name, string? email, CancellationToken ct = default)
    {
        var address = email?.Trim() ?? "";
        var at = address.IndexOf('@');
        if (at < 1 || at == address.Length - 1 || address.Length > 254) return null;
        var found = await _contactRepository.GetByEmailAsync(address, userId, organizationId, ct);
        if (found != null) return found.IsArchived ? null : found.Id;

        var who = string.IsNullOrWhiteSpace(name) ? address[..at] : name.Trim();
        var contact = await _contactRepository.AddAsync(new Contact
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Name = who.Length > 200 ? who[..200] : who,
            Email = address,
            Description = "Referred someone to the workspace.",
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);
        _logger.LogInformation("Contact {ContactId} made for the referrer of a lead from a website", contact.Id);
        return contact.Id;
    }

    private async Task<Result> CheckReferrerAsync(Guid contactId, Lead? lead, Guid userId, Guid? organizationId, CancellationToken ct)
    {
        var contact = await _contactRepository.GetByIdAsync(contactId, userId, organizationId, ct);
        if (contact == null) return DomainErrors.Lead.ReferrerNotFound;
        if (lead != null && (lead.ConvertedToContactId == contactId || contact.ConvertedFromLeadId == lead.Id))
            return DomainErrors.Lead.ReferrerIsSelf;
        // An archived contact already recorded as the referrer may stay; a new one may not.
        if (contact.IsArchived && lead?.ReferredByContactId != contactId) return DomainErrors.Lead.ReferrerArchived;
        return Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result> DeleteAsync(
        Guid id,
        Guid userId,
        Guid? organizationId,
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Deleting lead {LeadId} for user {UserId}",
            id, userId);

        var deleted = await _repository.DeleteAsync(id, userId, organizationId, ct);
        
        if (!deleted)
        {
            _logger.LogWarning(
                "Lead deletion failed: Lead {LeadId} not found",
                id);
            return DomainErrors.Lead.NotFound;
        }

        _logger.LogInformation(
            "Lead {LeadId} deleted successfully",
            id);

        return Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result> MergeAsync(Guid keepId, Guid dropId, Guid userId, Guid? organizationId, CancellationToken ct = default)
    {
        if (keepId == dropId) return DomainErrors.Lead.NotFound;
        var pipelineBefore = (await _repository.GetByIdAsync(keepId, userId, organizationId, ct))?.PipelineState;
        var merged = await _repository.MergeIntoAsync(keepId, dropId, userId, organizationId, ct);
        if (!merged) return DomainErrors.Lead.NotFound;
        _logger.LogInformation("Merged lead {DropId} into {KeepId}", dropId, keepId);

        // A kept lead with no pipeline takes the folded-in lead's, and with it that
        // lead's progress, so its status follows. A kept lead's own pipeline is left
        // as it was, and so is its status.
        var kept = await _repository.GetByIdAsync(keepId, userId, organizationId, ct);
        if (kept != null && !string.Equals(kept.PipelineState, pipelineBefore, StringComparison.Ordinal))
            await _statusSync.SaveAsync(kept, userId, organizationId, userId, ct);
        return Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result<ConvertLeadResult>> ConvertAsync(
        Guid leadId, 
        Guid userId, 
        Guid? organizationId, 
        ConvertLeadRequest request, 
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Converting lead {LeadId} for user {UserId}. CreateContact: {CreateContact}, CreateDeal: {CreateDeal}",
            leadId, userId, request.CreateContact, request.CreateDeal);

        var lead = await _repository.GetByIdAsync(leadId, userId, organizationId, ct);
        
        if (lead == null)
        {
            _logger.LogWarning(
                "Lead conversion failed: Lead {LeadId} not found",
                leadId);
            return DomainErrors.Lead.NotFound;
        }

        if (lead.IsConverted)
        {
            _logger.LogWarning(
                "Lead conversion failed: Lead {LeadId} is already converted",
                leadId);
            return DomainErrors.Lead.AlreadyConverted;
        }

        // A workspace that makes a customer only of someone who has signed and paid
        // (Organization.ConvertNeedsDeposit). Asked here, where every conversion ends, so the
        // list, the lead page and the API answer alike; and before anything is created, so a
        // refusal leaves no contact or deal behind.
        if (await ConvertNeedsDepositAsync(organizationId, ct) && !LeadPhases.ReadyToConvert(lead.PipelineState))
        {
            _logger.LogWarning(
                "Lead conversion failed: Lead {LeadId} has no signature and deposit recorded yet",
                leadId);
            return DomainErrors.Lead.NotReadyToConvert;
        }

        if (!request.CreateContact && !request.CreateDeal && request.ExistingDealId == null)
        {
            _logger.LogWarning(
                "Lead conversion failed: No conversion action specified for lead {LeadId}",
                leadId);
            return new Error("Lead.ConversionRequired", "At least one conversion action must be specified");
        }

        // The person a contact is made of: the lead, or an establishment's contact person.
        // A place with nobody named yet can still become a deal, just not a contact.
        var person = LeadKindRules.PersonOf(lead);
        if (request.CreateContact && !request.ExistingContactId.HasValue && (person.Name == null || person.Email == null))
            return new Error("Lead.ContactPersonMissing", lead.Kind == LeadKinds.Establishment
                ? "Add the contact person's name and email to make a contact of them, or convert to a deal only."
                : "This lead needs a name and an email to become a contact.");

        // Before anything is created, so a refused pipeline, stage, amount or currency
        // leaves no half-converted lead.
        decimal dealAmount = 0m;
        string dealCurrency = RegionalSettings.DefaultCurrency;
        if (request.CreateDeal && !request.ExistingDealId.HasValue)
        {
            var links = await _records.CheckLinksAsync(userId, organizationId, new RecordLinks
            {
                PipelineId = request.PipelineId,
                DealStageId = request.DealStageId,
            }, ct);
            if (links.IsFailure) return links.Error;

            var amount = DealMoney.AmountOf(request.DealAmount, request.DealValue);
            if (amount.IsFailure) return amount.Error;
            dealAmount = amount.Value ?? 0m;
            // The workspace's currency unless the conversion names another: a converted
            // deal used to have none, and was counted and shown as USD.
            var currency = DealMoney.CurrencyOf(request.DealCurrency, await _organizations.WorkspaceCurrencyAsync(organizationId, ct));
            if (currency.IsFailure) return currency.Error;
            dealCurrency = currency.Value;
        }

        // A deal to convert into must be one this workspace has. Asked together with
        // "create a deal", the id was stored as the lead's deal without any check.
        if (request.ExistingDealId is Guid existingDealId)
        {
            var links = await _records.CheckLinksAsync(userId, organizationId, new RecordLinks { DealId = existingDealId }, ct);
            if (links.IsFailure) return links.Error;
        }

        Guid? companyId = lead.CompanyId;
        Guid? newCompanyId = null;

        // Handle company creation/linking
        if (request.CreateNewCompany)
        {
            var companyName = string.IsNullOrWhiteSpace(request.NewCompanyName) 
                ? (lead.Company?.Name ?? lead.Name) 
                : request.NewCompanyName.Trim();
                
            if (!string.IsNullOrWhiteSpace(companyName))
            {
                var company = new Company
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    OrganizationId = organizationId,
                    Name = companyName,
                    CreatedAtUtc = DateTime.UtcNow,
                };
                if (lead.Kind == LeadKinds.Establishment)
                {
                    // What is known of the place goes with it.
                    company.Website = Blank(lead.Website);
                    company.Domain = DomainOf(lead.Website);
                    company.Industry = Blank(LeadKinds.TypeLabel(lead.EstablishmentType));
                    company.Location = Blank(LeadKindRules.Location(lead));
                }
                await _companyRepository.AddAsync(company, ct);
                companyId = company.Id;
                newCompanyId = company.Id;
                
                _logger.LogInformation(
                    "Created company {CompanyId} during lead conversion",
                    company.Id);
            }
        }
        else if (request.ExistingCompanyId.HasValue)
        {
            var existingCompany = await _companyRepository.GetByIdAsync(
                request.ExistingCompanyId.Value, userId, organizationId, ct);
                
            if (existingCompany == null)
            {
                _logger.LogWarning(
                    "Lead conversion failed: Company {CompanyId} not found",
                    request.ExistingCompanyId);
                return DomainErrors.Company.NotFound;
            }
            companyId = request.ExistingCompanyId;
        }

        Guid? contactId = request.ExistingContactId;
        
        // Validate existing contact if specified
        if (request.ExistingContactId.HasValue)
        {
            var existingContact = await _contactRepository.GetByIdAsync(
                request.ExistingContactId.Value, userId, organizationId, ct);
                
            if (existingContact == null)
            {
                _logger.LogWarning(
                    "Lead conversion failed: Contact {ContactId} not found",
                    request.ExistingContactId);
                return DomainErrors.Contact.NotFound;
            }
        }

        // Handle contact creation
        if (request.CreateContact && !request.ExistingContactId.HasValue)
        {
            var existingContactByEmail = await _contactRepository.GetByEmailAsync(
                person.Email!, userId, organizationId, ct);
                
            if (existingContactByEmail != null)
            {
                contactId = existingContactByEmail.Id;
                
                if (companyId.HasValue && existingContactByEmail.CompanyId != companyId)
                {
                    existingContactByEmail.CompanyId = companyId;
                    existingContactByEmail.UpdatedAtUtc = DateTime.UtcNow;
                    existingContactByEmail.UpdatedByUserId = userId;
                    await _contactRepository.UpdateAsync(existingContactByEmail, userId, organizationId, ct);
                }
                
                _logger.LogInformation(
                    "Reused existing contact {ContactId} for lead conversion",
                    contactId);
            }
            else
            {
                var contact = new Contact
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    OrganizationId = organizationId,
                    Name = person.Name!,
                    Email = person.Email!,
                    Phone = person.Phone,
                    JobTitle = lead.Kind == LeadKinds.Establishment ? Blank(lead.ContactPersonRole) : null,
                    CompanyId = companyId,
                    CreatedAtUtc = DateTime.UtcNow,
                    ConvertedFromLeadId = lead.Id,
                    ConvertedAtUtc = DateTime.UtcNow,
                };
                await _contactRepository.AddAsync(contact, ct);
                contactId = contact.Id;
                
                _logger.LogInformation(
                    "Created contact {ContactId} during lead conversion",
                    contact.Id);
            }
        }

        Guid? dealId = request.ExistingDealId;
        
        // Handle deal creation
        if (request.CreateDeal && !request.ExistingDealId.HasValue)
        {
            // The stage it goes into: the one asked for, else one on the pipeline asked for
            // (or the workspace's first). A conversion that named none put the deal on no
            // pipeline at all, so a workspace working on another one never found it.
            var placeStageId = request.DealStageId
                ?? await DefaultStageAsync(organizationId, request.PipelineId, request.DealStage, ct);
            var deal = new Deal
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                OrganizationId = organizationId,
                Name = string.IsNullOrWhiteSpace(request.DealName) ? lead.Name : request.DealName.Trim(),
                Currency = dealCurrency,
                Stage = request.DealStage?.Trim(),
                PipelineId = request.PipelineId,
                DealStageId = placeStageId,
                CompanyId = companyId,
                ContactId = contactId,
                CreatedAtUtc = DateTime.UtcNow,
            };
            DealMoney.SetAmount(deal, dealAmount);
            // As a deal created on the board: the stage decides its pipeline and stage
            // name, and its history starts with the stage it was converted into.
            if (placeStageId is Guid convertedStageId && _stages != null && organizationId is Guid stageOrg
                && await _stages.GetByIdAsync(convertedStageId, stageOrg, ct) is { } stage)
                DealStageMoves.Place(deal, stage, deal.CreatedAtUtc);
            if (DealStageMoves.Entered(deal, null, null, null, userId, deal.CreatedAtUtc) is { } entered)
                deal.StageChanges.Add(entered);
            await _dealRepository.AddAsync(deal, ct);
            dealId = deal.Id;
            
            _logger.LogInformation(
                "Created deal {DealId} during lead conversion",
                deal.Id);
        }
        else if (request.ExistingDealId.HasValue && contactId.HasValue)
        {
            var existingDeal = await _dealRepository.GetByIdAsync(
                request.ExistingDealId.Value, userId, organizationId, ct);
                
            if (existingDeal != null)
            {
                existingDeal.ContactId = contactId;
                existingDeal.UpdatedAtUtc = DateTime.UtcNow;
                existingDeal.UpdatedByUserId = userId;
                await _dealRepository.UpdateAsync(existingDeal, userId, organizationId, ct);
            }
        }

        // Mark lead as converted with full traceability. The contact, company and deal
        // above are already saved, so a lead saved by someone else meanwhile (a call
        // logged on it, the rescore, an email it opened: see IVersioned) is marked on
        // its newer copy. Refused, the conversion left them behind as strays, and the
        // retry it asked for made them all again.
        for (var attempt = 1; ; attempt++)
        {
            lead.IsConverted = true;
            lead.ConvertedAtUtc = DateTime.UtcNow;
            lead.UpdatedAtUtc = DateTime.UtcNow;
            lead.UpdatedByUserId = userId;

            // The contact and the deal it became, made here or chosen from those the
            // workspace has. Only the ones made here used to be kept, so a lead converted
            // into an existing deal showed no deal: no way to open it, no welcome letter.
            if (contactId.HasValue && (request.CreateContact || request.ExistingContactId.HasValue))
            {
                lead.ConvertedToContactId = contactId;
                // Asked for in so many words, so a contact deleted earlier no longer stands
                // in the way of the lead having one.
                lead.PersonContactRemovedAtUtc = null;
            }
            if (dealId.HasValue) lead.ConvertedToDealId = dealId;
            if (newCompanyId.HasValue) lead.ConvertedToCompanyId = newCompanyId;

            try
            {
                await _repository.UpdateAsync(lead, userId, organizationId, ct);
                break;
            }
            catch (ConcurrencyConflictException) when (attempt < 3)
            {
                var fresh = await _repository.GetByIdAsync(leadId, userId, organizationId, ct);
                if (fresh == null) return DomainErrors.Lead.NotFound;
                // Converted by another request in that moment, such as a second click.
                if (fresh.IsConverted) return DomainErrors.Lead.AlreadyConverted;
                lead = fresh;
            }
        }

        _logger.LogInformation(
            "Lead {LeadId} converted successfully. CompanyId: {CompanyId}, ContactId: {ContactId}, DealId: {DealId}",
            leadId, companyId, contactId, dealId);

        return new ConvertLeadResult(companyId, contactId, dealId);
    }

    /// <inheritdoc />
    public async Task<Result<LeadDto>> UnconvertAsync(Guid leadId, Guid userId, Guid? organizationId, CancellationToken ct = default)
    {
        _logger.LogInformation("Undoing the conversion of lead {LeadId} for user {UserId}", leadId, userId);

        var lead = await _repository.GetByIdAsync(leadId, userId, organizationId, ct);
        if (lead == null) return DomainErrors.Lead.NotFound;
        if (!lead.IsConverted) return DomainErrors.Lead.NotConverted;

        // A lead saved by someone else meanwhile is undone on its newer copy, as a
        // conversion marks it (see ConvertAsync).
        for (var attempt = 1; ; attempt++)
        {
            // The deal loses its lead with it, so it is for whoever may see that deal.
            if (lead.ConvertedToDealId is Guid became && await _dealRepository.IsHiddenAsync(became, userId, organizationId, ct))
                return DomainErrors.Deal.NotFound;

            lead.IsConverted = false;
            lead.ConvertedAtUtc = null;
            // The deal and the company it became stay in the workspace; the lead only stops
            // pointing at them, so converting it again starts from a clean lead. Its contact
            // link is kept: an open lead has a person contact too, and this is theirs.
            lead.ConvertedToDealId = null;
            lead.ConvertedToCompanyId = null;
            lead.UpdatedAtUtc = DateTime.UtcNow;
            lead.UpdatedByUserId = userId;

            try
            {
                // Through the status rule: it left the lead alone while it was converted, and
                // phases recorded since then may put it somewhere else.
                if (await _statusSync.SaveAsync(lead, userId, organizationId, userId, ct) == null)
                    return DomainErrors.Lead.NotFound;
                break;
            }
            catch (ConcurrencyConflictException) when (attempt < 3)
            {
                var fresh = await _repository.GetByIdAsync(leadId, userId, organizationId, ct);
                if (fresh == null) return DomainErrors.Lead.NotFound;
                // Undone by another request in that moment, such as a second click.
                if (!fresh.IsConverted) return DomainErrors.Lead.NotConverted;
                lead = fresh;
            }
        }

        _logger.LogInformation("Conversion of lead {LeadId} undone", leadId);

        // Read again for the names (company, owner) the page shows beside it.
        var undone = await _repository.GetByIdAsync(leadId, userId, organizationId, ct);
        return undone == null ? DomainErrors.Lead.NotFound : Map(undone);
    }

    /// <summary>
    /// Leads for a list, each with the relationships of its person contact (spouse or
    /// partner first), read in one query for the whole page.
    /// </summary>
    private async Task<List<LeadDto>> MapWithRelationshipsAsync(IReadOnlyList<Lead> leads, Guid userId, Guid? organizationId, CancellationToken ct)
    {
        var dtos = leads.Select(Map).ToList();
        if (_relationships == null) return dtos;
        var contactIds = leads.Where(l => l.ConvertedToContactId != null).Select(l => l.ConvertedToContactId!.Value).Distinct().ToList();
        if (contactIds.Count == 0) return dtos;
        var rows = await _relationships.ForContactsAsync(contactIds, userId, organizationId, ct);
        // A couple is a household: the leads list shows a spouse kept there as it shows one kept as a row.
        var households = organizationId is { } org && _households != null
            ? await _households.ForContactsAsync(org, contactIds, ct)
            : new Dictionary<Guid, HouseholdDto>();
        if (rows.Count == 0 && households.Count == 0) return dtos;
        for (var i = 0; i < leads.Count; i++)
        {
            if (leads[i].ConvertedToContactId is not Guid contactId) continue;
            var seen = ContactRelationshipService.WithHousehold(ContactRelationshipService.SeenFrom(rows, contactId),
                households.GetValueOrDefault(contactId), contactId);
            if (seen.Count > 0) dtos[i] = dtos[i] with { Relationships = seen };
        }
        return dtos;
    }

    private static LeadDto Map(Lead e) =>
        new LeadDto(
            e.Id,
            e.Name,
            e.Email,
            e.Phone,
            e.CompanyId,
            e.Company?.Name,
            e.Source,
            e.Status,
            e.LeadSourceId,
            e.LeadStatusId,
            e.LeadScore,
            e.LastContactedAt,
            e.Description,
            e.LifecycleStage,
            e.IsConverted,
            e.ConvertedAtUtc,
            e.CreatedAtUtc,
            e.AssignedToUserId,
            e.AssignedToUser?.Name,
            e.PipelineState,
            e.JobTitle,
            e.Country,
            e.Industry,
            e.CompanySize,
            e.FirstResponseAtUtc,
            e.FirstResponseDueAtUtc,
            e.SlaBreached,
            e.QueueId,
            null,
            e.TerritoryId,
            null,
            e.EmailOpenCount,
            e.EnrichedDomain,
            e.ScoreIsManual,
            e.ReferredByContactId,
            e.ReferredByContact?.Name,
            Version: e.Version,
            Kind: e.Kind,
            EstablishmentType: e.EstablishmentType,
            AddressLine: e.AddressLine,
            PostalCode: e.PostalCode,
            City: e.City,
            Website: e.Website,
            Seats: e.Seats,
            ContactPersonName: e.ContactPersonName,
            ContactPersonRole: e.ContactPersonRole,
            ContactPersonEmail: e.ContactPersonEmail,
            ContactPersonPhone: e.ContactPersonPhone,
            ConvertedToContactId: e.ConvertedToContactId,
            ConvertedToDealId: e.ConvertedToDealId,
            ConvertedToCompanyId: e.ConvertedToCompanyId,
            Language: e.Language);

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>
    /// The stage a converted deal goes into when none was named: on the pipeline named, else
    /// the workspace's first, the stage of the name given, else its first open stage. Null
    /// for a workspace without pipelines, whose board goes by stage names.
    /// </summary>
    private async Task<Guid?> DefaultStageAsync(Guid? organizationId, Guid? pipelineId, string? stageName, CancellationToken ct)
    {
        if (organizationId is not Guid org || _pipelines == null) return null;
        var pipelines = await _pipelines.GetByOrganizationIdAsync(org, ct);
        var pipeline = pipelineId is Guid wanted ? pipelines.FirstOrDefault(p => p.Id == wanted) : pipelines.FirstOrDefault();
        var stages = pipeline?.DealStages.OrderBy(st => st.DisplayOrder).ThenBy(st => st.Name).ToList();
        if (stages is not { Count: > 0 }) return null;
        var named = string.IsNullOrWhiteSpace(stageName)
            ? null
            : stages.FirstOrDefault(st => string.Equals(st.Name.Trim(), stageName.Trim(), StringComparison.OrdinalIgnoreCase));
        return (named ?? stages.FirstOrDefault(st => !st.IsWon && !st.IsLost) ?? stages[0]).Id;
    }

    /// <summary>
    /// Whether the workspace converts a lead only once its signature and its deposit are
    /// recorded (Organization.ConvertNeedsDeposit). Never for a personal workspace, which has no such setting.
    /// </summary>
    private async Task<bool> ConvertNeedsDepositAsync(Guid? organizationId, CancellationToken ct) =>
        organizationId is Guid org && _organizations != null
        && (await _organizations.GetByIdAsync(org, ct))?.ConvertNeedsDeposit == true;

    /// <summary>What the workspace's leads may be (Organization.LeadKinds); null for a personal workspace, which takes both.</summary>
    private async Task<string?> WorkspaceLeadKindsAsync(Guid? organizationId, CancellationToken ct) =>
        organizationId is Guid org && _organizations != null ? (await _organizations.GetByIdAsync(org, ct))?.LeadKinds : null;

    /// <summary>
    /// The company an establishment is: the workspace's company of that name (in the same
    /// city, when both say), else a new one with its website, address and type, as the
    /// person contact is for a person. A lead already linked to a company keeps it.
    /// </summary>
    private async Task EnsureEstablishmentCompanyAsync(Lead lead, Guid userId, Guid? organizationId, bool save, CancellationToken ct)
    {
        if (lead.CompanyId != null || string.IsNullOrWhiteSpace(lead.Name)) return;
        var name = lead.Name.Trim();
        var city = lead.City?.Trim();
        var sameName = (await _companyRepository.SearchAsync(userId, organizationId, name, ct, take: 25))
            .Where(c => string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        // A chain is one company; two places of one name in two cities are two.
        var match = sameName.FirstOrDefault(c => string.IsNullOrWhiteSpace(city) || string.IsNullOrWhiteSpace(c.Location)
            || c.Location.Contains(city, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            lead.CompanyId = match.Id;
            return;
        }
        var industry = LeadKinds.TypeLabel(lead.EstablishmentType);
        var company = new Company
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Name = name.Length > 256 ? name[..256] : name,
            Website = lead.Website,
            Domain = DomainOf(lead.Website),
            Industry = industry.Length == 0 ? null : industry,
            Location = LeadKindRules.Location(lead),
            CreatedAtUtc = DateTime.UtcNow,
        };
        lead.CompanyId = company.Id;
        if (!save) return;
        await _companyRepository.AddAsync(company, ct);
        _logger.LogInformation("Made company {CompanyId} for establishment lead {LeadId}", company.Id, lead.Id);
    }

    /// <summary>"pizzeria-roma.ch" from "https://www.pizzeria-roma.ch/menu".</summary>
    private static string? DomainOf(string? website)
    {
        if (string.IsNullOrWhiteSpace(website)) return null;
        var text = website.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        var host = uri.Host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }
}
