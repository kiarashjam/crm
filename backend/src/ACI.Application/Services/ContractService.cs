using System.Text.Json;
using System.Text.Json.Nodes;
using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.Common.Pdf;
using ACI.Application.Configuration;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ACI.Application.Services;

/// <summary>
/// The four automated steps: draft, edit, send-and-sign, countersign-and-distribute.
/// </summary>
/// <remarks>
/// <para>
/// Every transition goes through <see cref="ContractStateMachine"/>. Nothing here
/// decides for itself whether an action is legal — that table is the single
/// authority, so a new endpoint cannot accidentally grant a permission nobody
/// designed.
/// </para>
/// <para>
/// The contract flow also DRIVES the lead's five-phase pipeline rather than
/// sitting beside it: sending satisfies the Contract phase, execution satisfies
/// the Signature phase, and <see cref="ILeadStatusSync"/> carries that through to
/// the lead's status, score and automations on the server. The status used to be
/// worked out only in the browser, so a contract signed at night left a fully
/// executed contract next to a lead still reading "Contract Pending".
/// </para>
/// </remarks>
public class ContractService : IContractService
{
    private readonly IContractRepository _contracts;
    private readonly ILeadRepository _leads;
    private readonly IOrganizationRepository _organizations;
    private readonly IUserRepository _users;
    private readonly IEmailSender _email;
    private readonly EmailSettings _emailSettings;
    private readonly ILogger<ContractService> _logger;
    private readonly ILeadStatusSync _statusSync;

    public ContractService(
        IContractRepository contracts,
        ILeadRepository leads,
        IOrganizationRepository organizations,
        IUserRepository users,
        IEmailSender email,
        IOptions<EmailSettings> emailSettings,
        ILogger<ContractService> logger,
        ILeadStatusSync statusSync,
        ITenantContext? tenant = null,
        IClubApplications? admissions = null,
        IAutomationEngine? automations = null,
        IDealRepository? deals = null,
        IDealLineItemRepository? lineItems = null,
        IClubCatalog? catalog = null,
        IWorkspaceModules? modules = null,
        IContractDeposits? deposits = null,
        IDealService? dealService = null,
        IPrivateEventContracts? privateEvents = null,
        IAttachmentService? attachments = null,
        IAttachmentRepository? attachmentFiles = null)
    {
        _attachments = attachments;
        _attachmentFiles = attachmentFiles;
        _privateEvents = privateEvents;
        _deposits = deposits;
        _dealService = dealService;
        _deals = deals;
        _lineItems = lineItems;
        _catalog = catalog;
        _modules = modules;
        _automations = automations;
        _contracts = contracts;
        _leads = leads;
        _organizations = organizations;
        _users = users;
        _email = email;
        _emailSettings = emailSettings.Value;
        _logger = logger;
        _statusSync = statusSync;
        _tenant = tenant;
        _admissions = admissions;
    }

    private readonly ITenantContext? _tenant;
    private readonly IClubApplications? _admissions;
    private readonly IAutomationEngine? _automations;
    private readonly IDealRepository? _deals;
    private readonly IDealLineItemRepository? _lineItems;
    private readonly IClubCatalog? _catalog;
    private readonly IWorkspaceModules? _modules;
    private readonly IContractDeposits? _deposits;
    private readonly IDealService? _dealService;
    private readonly IPrivateEventContracts? _privateEvents;
    private readonly IAttachmentService? _attachments;
    private readonly IAttachmentRepository? _attachmentFiles;

    /// <summary>
    /// The workspace's rules for a signature, as the contract's lead or deal. A contract is
    /// signed once by each side (the state machine refuses a second signature), and a rule
    /// fires once for each contract and signature.
    /// </summary>
    private Task AnnounceSignatureAsync(Contract contract, string trigger, string signature, Guid actorUserId, CancellationToken ct) =>
        _automations == null
            ? Task.CompletedTask
            : _automations.DispatchAsync(trigger, new AutomationEvent(
                contract.OrganizationId, actorUserId, $"{contract.Id}:{signature}", contract.Title,
                LeadId: contract.LeadId, DealId: contract.DealId, Email: contract.CounterpartyEmail, ContractId: contract.Id), ct);

    /// <summary>
    /// Reads and writes as the contract's workspace until disposed. The counterparty signs
    /// in to nothing, so a signing link's request starts in no workspace; the link names
    /// the contract, and the contract its workspace (the lead it moves, its owner's notice).
    /// </summary>
    private IDisposable? ActFor(Contract contract) => _tenant?.ActFor(contract.OrganizationId, contract.CreatedByUserId);

    /* ------------------------------------------------------- step 1: draft */

    public async Task<Result<ContractDto>> CreateDraftAsync(
        Guid userId, Guid organizationId, CreateContractDraftRequest request, CancellationToken ct = default)
    {
        var org = await _organizations.GetByIdAsync(organizationId, ct);
        var orgName = org?.Name ?? "";

        Lead? lead = null;
        if (request.LeadId.HasValue)
        {
            lead = await _leads.GetByIdAsync(request.LeadId.Value, userId, organizationId, ct);
            if (lead is null) return Result.Failure<ContractDto>(DomainErrors.Contract.LeadNotFound);
        }

        // The deal: the one named, or the one the lead became. Read as this person, so a private
        // deal they may not see cannot be drafted on, or have its figures merged into a contract.
        Deal? deal = null;
        if ((request.DealId ?? lead?.ConvertedToDealId) is Guid dealId && _deals != null)
        {
            deal = await _deals.GetByIdAsync(dealId, userId, organizationId, ct);
            if (deal is null && (request.DealId.HasValue || await _deals.IsHiddenAsync(dealId, userId, organizationId, ct)))
                return Result.Failure<ContractDto>(DomainErrors.Contract.DealNotFound);
        }
        // A deal's contract is with the lead it came from, when it came from one: countersigning
        // then moves that lead's pipeline and finds the membership application started on it.
        if (lead is null && deal != null && await _contracts.LeadOfDealAsync(deal.Id, organizationId, ct) is Guid leadOfDeal)
            lead = await _leads.GetByIdAsync(leadOfDeal, userId, organizationId, ct);

        var tier = await TierAsync(organizationId, request.MembershipTier, ct);
        if (tier.IsFailure) return Result.Failure<ContractDto>(tier.Error);
        var culture = ContractDealFields.CultureOf(org?.Locale);
        DepositAsk? deposit = null;
        if (request.DepositAmount is { } asked)
        {
            var checkedAsk = await DepositAskAsync(organizationId, userId, tier.Value, asked, ct);
            if (checkedAsk.IsFailure) return Result.Failure<ContractDto>(checkedAsk.Error);
            deposit = checkedAsk.Value;
        }

        var lines = deal != null && _lineItems != null
            ? (await _lineItems.ListAsync(deal.Id, ct)).Select(l => new ContractFeeLine(l.Name, l.Quantity, l.UnitPrice, l.VatRate)).ToList()
            : new List<ContractFeeLine>();
        var template = !string.IsNullOrWhiteSpace(request.TemplateOverride) ? request.TemplateOverride!
            : lines.Count > 0 ? ContractTemplate.DealTemplate
            : ContractTemplate.DefaultTemplate;

        var person = Counterparty(lead, deal);
        var values = BuildMergeValues(orgName, person, deal, lines, tier.Value, culture, request.Values);
        if (deposit != null && !(request.Values?.ContainsKey("contract.depositClause") ?? false))
            values["contract.depositClause"] = ContractTemplate.DepositClause(ContractDealFields.Money(deposit.Amount, deposit.Currency, culture));
        var merged = ContractTemplate.Fill(template, values, ContractTemplate.OptionalFields);

        var now = DateTime.UtcNow;
        var contract = new Contract
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            LeadId = lead?.Id ?? request.LeadId,
            DealId = deal?.Id ?? request.DealId,
            Status = ContractStatuses.Draft,
            Title = string.IsNullOrWhiteSpace(request.Title)
                ? (person.Name is null ? "Contract" : $"Membership Agreement — {person.Name}")
                : request.Title!.Trim(),
            Body = merged.Body,
            CounterpartyName = person.Name ?? "",
            CounterpartyEmail = person.Email ?? "",
            MembershipTier = tier.Value,
            DepositAmount = deposit?.Amount,
            DepositCurrency = deposit?.Currency,
            CreatedByUserId = userId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };

        await _contracts.AddAsync(contract, ct);
        await LogEventAsync(contract.Id, "created", $"Draft generated from template", userId, null, null, null, ct);

        return Result.Success(await ToDtoAsync(contract, ct));
    }

    /// <summary>
    /// The values a template can draw on.
    /// </summary>
    /// <remarks>
    /// Caller-supplied values win over derived ones, so a CRM user can correct a
    /// name for this contract without editing the lead. Anything absent is left
    /// unresolved rather than blanked — see <see cref="ContractTemplate"/>.
    /// </remarks>
    private static Dictionary<string, string?> BuildMergeValues(
        string orgName, (string? Name, string? Email, string? Phone) person, Deal? deal, IReadOnlyList<ContractFeeLine> lines,
        string? tier, System.Globalization.CultureInfo culture, IReadOnlyDictionary<string, string?>? overrides)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["org.name"] = orgName,
            ["today"] = DateTime.UtcNow.ToString("d MMMM yyyy"),
            ["lead.name"] = person.Name,
            ["lead.email"] = person.Email,
            // A clause rather than a bare value, so a lead with no phone number
            // produces a sentence that still reads correctly instead of a dangling
            // comma. The template asks for the clause, not the number.
            //
            // EMPTY, not null, when there is no phone. Null meant "unresolved", so
            // every lead without a phone number produced a draft showing the literal
            // "{{lead.phoneClause}}" — and sending is refused while any placeholder
            // is unresolved, so that contract could never be sent at all. See
            // ContractTemplate.OptionalFields.
            ["lead.phoneClause"] = string.IsNullOrWhiteSpace(person.Phone) ? "" : $", {person.Phone}",
            ["contract.tier"] = tier,
            // No deposit asked yet: the clause says nothing (ContractTemplate.OptionalFields).
            ["contract.depositClause"] = "",
        };

        if (deal is not null)
        {
            // The deal's figures, in its own currency: its line items as the fee table, and
            // their total (or the deal's value, when it has no lines) as the fee itself, so
            // what was quoted is what gets signed without anybody typing it again.
            var dealFields = ContractDealFields.For(deal.Name, deal.Amount, deal.Currency, lines, culture);
            foreach (var (key, value) in dealFields) values[key] = value;
            if (dealFields.TryGetValue("deal.total", out var fee)) values["contract.fee"] = fee;
        }

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides) values[key] = value;
        }
        return values;
    }

    /// <summary>
    /// Whom the contract is with: the lead, or, for a deal that came from no lead, the deal's
    /// contact. The template calls them <c>lead.*</c> either way.
    /// </summary>
    private static (string? Name, string? Email, string? Phone) Counterparty(Lead? lead, Deal? deal) =>
        lead is not null ? (lead.Name, lead.Email, lead.Phone)
        : deal?.Contact is { } contact ? (contact.Name, contact.Email, contact.Phone)
        : (null, null, null);

    /// <summary>
    /// The membership tier a contract names, as the club's catalogue spells it: one of its
    /// tiers on sale, in a workspace whose club is turned on. None asked for is none.
    /// </summary>
    private async Task<Result<string?>> TierAsync(Guid organizationId, string? requested, CancellationToken ct)
    {
        var name = requested?.Trim();
        if (string.IsNullOrEmpty(name)) return Result.Success<string?>(null);
        if (_modules != null && !await _modules.IsOnAsync(organizationId, Domain.Common.WorkspaceModules.Club, ct))
            return Result.Failure<string?>(DomainErrors.Contract.ClubOff);
        if (_catalog == null) return Result.Success<string?>(name.Length > 32 ? name[..32] : name);
        var tier = await _catalog.TierAsync(organizationId, name, ct);
        if (tier == null) return Result.Failure<string?>(DomainErrors.Club.TierUnknown(name));
        if (!tier.IsActive) return Result.Failure<string?>(DomainErrors.Club.TierNotOnSale(tier.Name));
        return Result.Success<string?>(tier.Name);
    }

    /// <summary>
    /// A deposit a contract may ask for (IContractDeposits.CheckAskAsync): only on a membership
    /// contract, because the deposit goes on the member's account once they are admitted.
    /// </summary>
    private async Task<Result<DepositAsk>> DepositAskAsync(Guid organizationId, Guid userId, string? tier, decimal amount, CancellationToken ct)
    {
        if (tier is null) return Result.Failure<DepositAsk>(DomainErrors.ContractDeposit.NeedsTier);
        if (_deposits is null) return Result.Failure<DepositAsk>(DomainErrors.ContractDeposit.NoWayToPay);
        return await _deposits.CheckAskAsync(organizationId, userId, amount, ct);
    }

    /// <summary>The deposit as the contract's text writes it, in the workspace's number format.</summary>
    private async Task<string?> DepositMoneyAsync(Contract contract, CancellationToken ct)
    {
        if (contract.DepositAmount is not { } amount) return null;
        var org = await _organizations.GetByIdAsync(contract.OrganizationId, ct);
        return ContractDealFields.Money(amount, contract.DepositCurrency ?? "", ContractDealFields.CultureOf(org?.Locale));
    }

    /* -------------------------------------------------------- step 2: edit */

    public async Task<Result<ContractDto>> UpdateDraftAsync(
        Guid contractId, Guid userId, Guid organizationId, UpdateContractRequest request, CancellationToken ct = default)
    {
        var contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
        if (contract is null) return Result.Failure<ContractDto>(DomainErrors.Contract.NotFound);

        // The gate that matters most. Editing after sending would mean the
        // counterparty signs one text while we keep another.
        if (!ContractStateMachine.Can(contract.Status, ContractActions.Edit))
        {
            return Result.Failure<ContractDto>(DomainErrors.Contract.NotAllowedInThisState);
        }

        if (request.MembershipTier is not null || request.Clears(nameof(request.MembershipTier)))
        {
            var tier = await TierAsync(organizationId, request.MembershipTier, ct);
            if (tier.IsFailure) return Result.Failure<ContractDto>(tier.Error);
            contract.MembershipTier = tier.Value;
        }
        if (request.Body is not null) contract.Body = request.Body;

        // The deposit, and the sentence the draft wrote about it: changed together, so the text
        // keeps saying what the signer will be asked to pay. A text someone rewrote is left as
        // they wrote it, and sending checks it still says the deposit.
        var depositChanges = request.DepositAmount is not null || request.Clears(nameof(request.DepositAmount));
        if (depositChanges || (contract.DepositAmount != null && contract.MembershipTier == null))
        {
            var previous = await DepositMoneyAsync(contract, ct);
            if (request.DepositAmount is { } asked)
            {
                var ask = await DepositAskAsync(organizationId, userId, contract.MembershipTier, asked, ct);
                if (ask.IsFailure) return Result.Failure<ContractDto>(ask.Error);
                (contract.DepositAmount, contract.DepositCurrency) = (ask.Value.Amount, ask.Value.Currency);
            }
            else if (depositChanges)
            {
                if (contract.DepositAmount != null && _deposits != null)
                {
                    // Taking a deposit off is a money decision as much as asking for one.
                    var ask = await _deposits.CheckAskAsync(organizationId, userId, contract.DepositAmount.Value, ct);
                    if (ask.IsFailure && ask.Error.Code.StartsWith("Permission.", StringComparison.Ordinal)) return Result.Failure<ContractDto>(ask.Error);
                }
                (contract.DepositAmount, contract.DepositCurrency) = (null, null);
            }
            else return Result.Failure<ContractDto>(DomainErrors.ContractDeposit.NeedsTier);

            var oldClause = ContractTemplate.DepositClause(previous);
            var newClause = ContractTemplate.DepositClause(await DepositMoneyAsync(contract, ct));
            if (oldClause.Length > 0 && contract.Body.Contains(oldClause, StringComparison.Ordinal))
                contract.Body = contract.Body.Replace(oldClause, newClause, StringComparison.Ordinal);
        }
        if (request.Title is not null) contract.Title = request.Title.Trim();
        if (request.CounterpartyName is not null) contract.CounterpartyName = request.CounterpartyName.Trim();
        if (request.CounterpartyEmail is not null) contract.CounterpartyEmail = request.CounterpartyEmail.Trim();
        contract.UpdatedAtUtc = DateTime.UtcNow;

        if (!await _contracts.UpdateAsync(contract, ct))
            return Result.Failure<ContractDto>(DomainErrors.Contract.ChangedByAnother);
        await LogEventAsync(contract.Id, "edited", "Draft edited", userId, null, null, null, ct);

        return Result.Success(await ToDtoAsync(contract, ct));
    }

    /* -------------------------------------------------------- step 3: send */

    public async Task<Result<SendContractResult>> SendAsync(
        Guid contractId, Guid userId, Guid organizationId, bool resend, CancellationToken ct = default)
    {
        var contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
        if (contract is null) return Result.Failure<SendContractResult>(DomainErrors.Contract.NotFound);

        var action = resend ? ContractActions.Resend : ContractActions.Send;
        if (!ContractStateMachine.Can(contract.Status, action))
        {
            return Result.Failure<SendContractResult>(DomainErrors.Contract.NotAllowedInThisState);
        }

        if (string.IsNullOrWhiteSpace(contract.Body))
            return Result.Failure<SendContractResult>(DomainErrors.Contract.BodyRequired);
        if (string.IsNullOrWhiteSpace(contract.CounterpartyEmail))
            return Result.Failure<SendContractResult>(DomainErrors.Contract.CounterpartyEmailRequired);
        if (!contract.CounterpartyEmail.Contains('@'))
            return Result.Failure<SendContractResult>(DomainErrors.Contract.CounterpartyEmailInvalid);

        // Refuse to post a contract that still says "Dear {{lead.name}},".
        var unresolved = UnresolvedIn(contract.Body);
        if (unresolved.Count > 0)
            return Result.Failure<SendContractResult>(DomainErrors.Contract.HasUnresolvedFields);
        // A deposit the signed text never mentions would be money asked for outside the agreement.
        if (await DepositMoneyAsync(contract, ct) is { } depositMoney && !contract.Body.Contains(depositMoney, StringComparison.Ordinal))
            return Result.Failure<SendContractResult>(DomainErrors.ContractDeposit.NotInText(depositMoney));

        var now = DateTime.UtcNow;

        // A resend necessarily ROTATES the token, and the state machine allows it
        // only from `sent`. Only the hash is stored, so the raw value in the first
        // email cannot be recovered to send again — there is no version of this
        // that reuses the old link. Rotating is the honest option: exactly one link
        // is ever live, and a resend says which. The alternative, storing the raw
        // token so it could be re-sent, would put a signable secret in the database.
        var rawToken = ContractSigningToken.CreateRawToken();
        contract.SigningTokenHash = ContractSigningToken.HashRawToken(rawToken);
        contract.SigningTokenExpiresAtUtc = now.Add(ContractSigningToken.Lifetime);
        if (resend)
        {
            _logger.LogInformation(
                "Contract {ContractId} resent; any previous signing link is now dead", contract.Id);
        }

        contract.Status = ContractStatuses.Sent;
        contract.SentAtUtc ??= now;
        contract.SentByUserId = userId;
        // Frozen here, and never recomputed. If the stored body were ever altered
        // after this point, it would no longer match.
        contract.BodyHashAtSend = ContractSigningToken.HashBody(contract.Body);
        contract.UpdatedAtUtc = now;

        // Refused rather than forced. Losing this race means somebody voided the
        // contract, or sent it, in the moment between the check and the write —
        // and writing anyway would mint a second live signing link, which is the
        // one thing the state machine's no-double-send rule exists to prevent.
        if (!await _contracts.UpdateAsync(contract, ct))
            return Result.Failure<SendContractResult>(DomainErrors.Contract.ChangedByAnother);
        // The deposit, frozen with the text: what the signer will be asked to pay.
        if (_deposits != null) await _deposits.OpenAsync(contract, ct);

        var org = await _organizations.GetByIdAsync(organizationId, ct);
        var signingUrl = BuildSigningUrl(rawToken);

        var emailSent = await _email.SendContractForSignatureEmailAsync(
            contract.CounterpartyEmail, contract.CounterpartyName,
            org?.Name ?? "", contract.Title, signingUrl,
            await _contracts.LanguageOfAsync(contract, ct),
            // The whole agreement, so they can read it before deciding to follow a
            // link. Watermarked unsigned, so it cannot be mistaken for the executed
            // copy that arrives later.
            DocumentAttachment(contract, org?.Name ?? ""), ct);

        await LogEventAsync(
            contract.Id,
            resend ? "resent" : "sent",
            emailSent
                ? $"Sent to {contract.CounterpartyEmail}"
                // Recorded as what actually happened. The contract IS sent — the
                // link is live — but nobody has been told, and that distinction has
                // to survive into the audit trail.
                : $"Link created for {contract.CounterpartyEmail}, but the email could not be sent",
            userId, null, null, null, ct);

        await ApplyPipelineEffectAsync(contract, userId, organizationId, userId, ct);

        var dto = await ToDtoAsync(contract, ct);
        return Result.Success(new SendContractResult(dto with { SigningUrl = signingUrl }, emailSent, signingUrl));
    }

    /* ------------------------------------ step 3b: the counterparty signs */

    public async Task<Result<PublicContractDto>> GetByTokenAsync(
        string rawToken, string? ip, string? userAgent, CancellationToken ct = default)
    {
        var (contract, error) = await ResolveTokenAsync(rawToken, ct);
        if (contract is null) return Result.Failure<PublicContractDto>(error);
        using var acting = ActFor(contract);

        if (contract.FirstViewedAtUtc is null)
        {
            contract.FirstViewedAtUtc = DateTime.UtcNow;
            // The only place a lost race is ignored: this stamps "they opened it",
            // and failing to record that must never stop them reading the contract.
            await _contracts.UpdateAsync(contract, ct);
            await LogEventAsync(contract.Id, "viewed", "Opened by the counterparty",
                null, contract.CounterpartyName, ip, userAgent, ct);
        }

        return Result.Success(await ToPublicDtoAsync(contract, ct));
    }

    public async Task<Result<PublicContractDto>> SignByTokenAsync(
        string rawToken, SignContractRequest request, string? ip, string? userAgent, CancellationToken ct = default)
    {
        var (contract, error) = await ResolveTokenAsync(rawToken, ct);
        if (contract is null) return Result.Failure<PublicContractDto>(error);
        using var acting = ActFor(contract);

        if (!ContractStateMachine.Can(contract.Status, ContractActions.ClientSign))
            return Result.Failure<PublicContractDto>(DomainErrors.Contract.NotAllowedInThisState);
        if (!ContractStateMachine.IsSignatureNameValid(request.SignatureName))
            return Result.Failure<PublicContractDto>(DomainErrors.Contract.SignatureNameRequired);
        // Required rather than implied by submitting: the tick is what turns a
        // typed name into an act of agreement.
        if (!request.Agreed)
            return Result.Failure<PublicContractDto>(DomainErrors.Contract.ConsentRequired);

        var now = DateTime.UtcNow;
        contract.Status = ContractStatuses.SignedByClient;
        contract.ClientSignatureName = request.SignatureName.Trim();
        contract.ClientSignedAtUtc = now;
        contract.ClientSignatureIp = ip;
        contract.ClientSignatureUserAgent = userAgent;
        contract.UpdatedAtUtc = now;

        // THE gate that matters. Two people can hold the same link, and a retried
        // POST is the same thing. Without this both saves succeeded and the row
        // kept the second signer's name over the first's, with two "signed" rows
        // in the audit trail — so "cannot sign twice" was advice, not a rule.
        if (!await _contracts.UpdateAsync(contract, ct))
            return Result.Failure<PublicContractDto>(DomainErrors.Contract.ChangedByAnother);

        await LogEventAsync(contract.Id, "signed",
            $"Signed by {contract.ClientSignatureName}", null, contract.ClientSignatureName, ip, userAgent, ct);

        await NotifyOwnerOfSignatureAsync(contract, ct);
        // Nobody in the workspace signed: the rules act as whoever made the contract.
        await AnnounceSignatureAsync(contract, AutomationCatalog.ContractSigned, "signed", contract.CreatedByUserId, ct);

        return Result.Success(await ToPublicDtoAsync(contract, ct));
    }

    public async Task<Result<PublicContractDto>> DeclineByTokenAsync(
        string rawToken, DeclineContractRequest request, string? ip, string? userAgent, CancellationToken ct = default)
    {
        var (contract, error) = await ResolveTokenAsync(rawToken, ct);
        if (contract is null) return Result.Failure<PublicContractDto>(error);
        using var acting = ActFor(contract);

        if (!ContractStateMachine.Can(contract.Status, ContractActions.Decline))
            return Result.Failure<PublicContractDto>(DomainErrors.Contract.NotAllowedInThisState);

        var now = DateTime.UtcNow;
        contract.Status = ContractStatuses.Declined;
        contract.ClosedReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason!.Trim();
        contract.UpdatedAtUtc = now;
        // Terminal from here. Without this the full text of a declined agreement
        // stayed readable at an anonymous URL for the rest of the token's thirty days.
        ExpireLinkSoon(contract);
        if (!await _contracts.UpdateAsync(contract, ct))
            return Result.Failure<PublicContractDto>(DomainErrors.Contract.ChangedByAnother);

        await LogEventAsync(contract.Id, "declined",
            contract.ClosedReason ?? "Declined by the counterparty",
            null, contract.CounterpartyName, ip, userAgent, ct);
        await CloseDepositAsync(contract, ct);

        // Their decision, and the pipeline has a word for it. Nobody in the workspace
        // made the change, so the status history credits nobody.
        await ApplyPipelineEffectAsync(contract, contract.CreatedByUserId, contract.OrganizationId, null, ct);

        return Result.Success(await ToPublicDtoAsync(contract, ct));
    }

    /* ------------------------------------- signed outside CadenceE: the copy */

    /// <summary>What a signed copy may be: a PDF, or a photo of the signed pages.</summary>
    private static readonly IReadOnlyDictionary<string, string> SignedCopyTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
    };

    /// <summary>The type a file's first bytes say it is, of those a signed copy may be.</summary>
    private static string? SignedCopyTypeOf(byte[] content) =>
        content.Length >= 4 && content[0] == 0x25 && content[1] == 0x50 && content[2] == 0x44 && content[3] == 0x46 ? "application/pdf"
        : content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF ? "image/jpeg"
        : content.Length >= 8 && content[0] == 0x89 && content[1] == 0x50 && content[2] == 0x4E && content[3] == 0x47 ? "image/png"
        : null;

    public async Task<Result<ContractDto>> RecordSignedCopyAsync(
        Guid userId, string? userName, Guid organizationId, RecordSignedCopyRequest request, CancellationToken ct = default)
    {
        if (_attachments == null) return Result.Failure<ContractDto>(DomainErrors.Contract.DocumentUnavailable);
        if (request.Content.Length == 0) return Result.Failure<ContractDto>(DomainErrors.Attachment.Empty);
        if (request.Content.Length > AttachmentService.MaxBytes) return Result.Failure<ContractDto>(DomainErrors.Attachment.TooLarge);
        // What it is, by its content and its name both: a renamed file is not taken for a contract.
        var type = SignedCopyTypeOf(request.Content);
        if (type == null || !SignedCopyTypes.TryGetValue(Path.GetExtension(request.FileName ?? ""), out var named) || named != type)
            return Result.Failure<ContractDto>(DomainErrors.Contract.SignedCopyType);

        var today = DateTime.UtcNow.Date;
        var signedOn = request.SignedOn?.Date ?? today;
        // A day ahead for the time zones east of UTC, where it is already tomorrow.
        if (signedOn > today.AddDays(1)) return Result.Failure<ContractDto>(DomainErrors.Contract.SignedOnInFuture);

        // The contract it signs: one drafted or sent here, or a new one for the deal or lead.
        Contract? contract = null;
        if (request.ContractId is Guid contractId)
        {
            contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
            if (contract is null) return Result.Failure<ContractDto>(DomainErrors.Contract.NotFound);
            if (ContractStateMachine.IsTerminal(contract.Status))
                return Result.Failure<ContractDto>(DomainErrors.Contract.NotAllowedInThisState);
        }

        Deal? deal = null;
        if ((request.DealId ?? contract?.DealId) is Guid dealId && _deals != null)
        {
            // Read as this person, so a private deal they may not open cannot be signed for.
            deal = await _deals.GetByIdAsync(dealId, userId, organizationId, ct);
            if (deal is null) return Result.Failure<ContractDto>(DomainErrors.Contract.DealNotFound);
        }
        Lead? lead = null;
        var leadId = request.LeadId ?? contract?.LeadId;
        if (leadId is null && deal != null) leadId = await _contracts.LeadOfDealAsync(deal.Id, organizationId, ct);
        if (leadId is Guid lid)
        {
            lead = await _leads.GetByIdAsync(lid, userId, organizationId, ct);
            if (lead is null && request.LeadId.HasValue) return Result.Failure<ContractDto>(DomainErrors.Contract.LeadNotFound);
            // Nor for a lead that became such a deal.
            if (deal is null && lead?.ConvertedToDealId is Guid became && _deals != null && await _deals.IsHiddenAsync(became, userId, organizationId, ct))
                return Result.Failure<ContractDto>(DomainErrors.Contract.DealNotFound);
        }
        if (deal is null && lead is null) return Result.Failure<ContractDto>(DomainErrors.Contract.SignedCopyNeedsRecord);

        // The copy is kept with the deal, or the lead, as any file attached to it, so it is found
        // there too and goes when the record goes.
        var stored = await _attachments.UploadAsync(userId, userName, organizationId, new AttachmentUpload(
            deal != null ? RecordTypes.Deal : RecordTypes.Lead, deal?.Id ?? lead!.Id, request.FileName!, type, request.Content), ct);
        if (stored.IsFailure) return Result.Failure<ContractDto>(stored.Error);

        var now = DateTime.UtcNow;
        var person = Counterparty(lead, deal);
        var isNew = contract is null;
        contract ??= new Contract
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            LeadId = lead?.Id,
            DealId = deal?.Id,
            Title = person.Name is null ? "Signed contract" : $"Signed contract — {person.Name}",
            Body = "",
            CounterpartyName = person.Name ?? "",
            CounterpartyEmail = person.Email ?? "",
            CreatedByUserId = userId,
            CreatedAtUtc = now,
        };
        var signer = string.IsNullOrWhiteSpace(request.SignedBy)
            ? (string.IsNullOrWhiteSpace(contract.CounterpartyName) ? "The other party" : contract.CounterpartyName)
            : request.SignedBy.Trim();
        if (signer.Length > 300) signer = signer[..300];
        var ours = string.IsNullOrWhiteSpace(userName) ? "CadenceE" : userName.Trim();

        contract.Status = ContractStatuses.Countersigned;
        contract.DealId ??= deal?.Id;
        contract.LeadId ??= lead?.Id;
        contract.ClientSignatureName = signer;
        contract.ClientSignedAtUtc = DateTime.SpecifyKind(signedOn, DateTimeKind.Utc);
        contract.CounterSignatureName = ours.Length > 300 ? ours[..300] : ours;
        contract.CounterSignedAtUtc = now;
        contract.CounterSignedByUserId = userId;
        contract.SignedCopyAttachmentId = stored.Value.Id;
        contract.UpdatedAtUtc = now;
        // A link sent for it signs nothing now: it was signed another way.
        contract.SigningTokenHash = null;
        contract.SigningTokenExpiresAtUtc = null;

        if (isNew) await _contracts.AddAsync(contract, ct);
        else if (!await _contracts.UpdateAsync(contract, ct))
        {
            // Someone signed or voided it here meanwhile: the copy stays with the deal, the contract as they left it.
            return Result.Failure<ContractDto>(DomainErrors.Contract.ChangedByAnother);
        }

        await LogEventAsync(contract.Id, "signed_elsewhere",
            $"Signed outside CadenceE by {signer} on {signedOn:d MMM yyyy}; signed copy \"{stored.Value.FileName}\" uploaded by {ours}",
            userId, ours, null, null, ct);

        // What an executed contract does, as a countersignature does it, but nothing is emailed:
        // the signed copy was made, and passed on, outside CadenceE.
        await ApplyPipelineEffectAsync(contract, userId, organizationId, userId, ct);
        await WinDealAsync(contract, userId, organizationId, ct);
        await AdmitMemberAsync(contract, userId, ct);
        await ConfirmPrivateEventAsync(contract, ct);
        await SettleDepositAsync(contract, userId, ct);
        await AnnounceSignatureAsync(contract, AutomationCatalog.ContractCountersigned, "countersigned", userId, ct);

        return Result.Success(await ToDtoAsync(contract, ct));
    }

    /* ------------------------------------------------- step 4: countersign */

    public async Task<Result<ContractDto>> CountersignAsync(
        Guid contractId, Guid userId, Guid organizationId, SignContractRequest request, string? ip, CancellationToken ct = default)
    {
        var contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
        if (contract is null) return Result.Failure<ContractDto>(DomainErrors.Contract.NotFound);

        // Refused unless the counterparty has already signed, so an "executed"
        // contract can never carry only our own signature.
        if (!ContractStateMachine.Can(contract.Status, ContractActions.Countersign))
            return Result.Failure<ContractDto>(DomainErrors.Contract.NotAllowedInThisState);

        // The one place the tamper-evidence is actually checked. The hash is frozen
        // at send and printed to both parties; if the stored text no longer matches
        // it, the counterparty signed something other than what is now on record,
        // and executing it would put our signature on the wrong document and mail
        // both parties a hash that does not describe what they are reading.
        if (!BodyMatchesHash(contract))
        {
            _logger.LogError(
                "Contract {ContractId} body no longer matches BodyHashAtSend; refusing to countersign",
                contract.Id);
            await LogEventAsync(contract.Id, "tamper_detected",
                "The contract text no longer matches the hash recorded when it was sent",
                userId, null, ip, null, ct);
            return Result.Failure<ContractDto>(DomainErrors.Contract.BodyChangedSinceSend);
        }

        if (!ContractStateMachine.IsSignatureNameValid(request.SignatureName))
            return Result.Failure<ContractDto>(DomainErrors.Contract.SignatureNameRequired);
        if (!request.Agreed)
            return Result.Failure<ContractDto>(DomainErrors.Contract.ConsentRequired);

        var now = DateTime.UtcNow;
        contract.Status = ContractStatuses.Countersigned;
        contract.CounterSignatureName = request.SignatureName.Trim();
        contract.CounterSignedAtUtc = now;
        contract.CounterSignedByUserId = userId;
        contract.CounterSignatureIp = ip;
        contract.UpdatedAtUtc = now;
        // A contract drafted on a lead is for the deal the lead became since, if it did: named
        // here, with the signature, so the deal's page and the member's find it by its deal.
        if (contract.DealId is null && contract.LeadId is Guid signedLead)
            contract.DealId = await _contracts.DealOfLeadAsync(signedLead, organizationId, ct);
        // Terminal from here, so nothing — not even void — can kill the link later.
        ExpireLinkSoon(contract);
        if (!await _contracts.UpdateAsync(contract, ct))
            return Result.Failure<ContractDto>(DomainErrors.Contract.ChangedByAnother);

        await LogEventAsync(contract.Id, "countersigned",
            $"Countersigned by {contract.CounterSignatureName}", userId, contract.CounterSignatureName, ip, null, ct);

        await ApplyPipelineEffectAsync(contract, userId, organizationId, userId, ct);
        await WinDealAsync(contract, userId, organizationId, ct);
        await AdmitMemberAsync(contract, userId, ct);
        await ConfirmPrivateEventAsync(contract, ct);
        // The deposit the signer paid goes on the account of the member just admitted (once:
        // the ledger holds it under the provider's id). One not paid yet goes on it when it is.
        await SettleDepositAsync(contract, userId, ct);
        await SendExecutedCopiesAsync(contract, userId, ct);
        await AnnounceSignatureAsync(contract, AutomationCatalog.ContractCountersigned, "countersigned", userId, ct);

        return Result.Success(await ToDtoAsync(contract, ct));
    }

    /// <summary>
    /// An executed contract is a won deal: the contract's deal is marked won through the deal
    /// service, as the deal page's Won button does, so it moves to its pipeline's won stage, the
    /// move is written to its stage history, and the workspace's deal.won rules and webhooks fire.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Done as the person who countersigned, who may open the deal as they may the contract. One
    /// made private at that very moment is marked won as the person who drafted the contract on
    /// it: the signature is the workspace's fact whoever adds it. A deal already won is left as
    /// it is, its close date included.
    /// </para>
    /// <para>
    /// The contract is executed whatever happens here; a deal that cannot be marked won (deleted
    /// since, say) is written on the contract's trail instead of failing the signature.
    /// </para>
    /// </remarks>
    private async Task WinDealAsync(Contract contract, Guid userId, Guid organizationId, CancellationToken ct)
    {
        if (_dealService is null || _deals is null || contract.DealId is not Guid dealId) return;
        try
        {
            foreach (var actor in new[] { userId, contract.CreatedByUserId }.Distinct())
            {
                var deal = await _deals.GetByIdAsync(dealId, actor, organizationId, ct);
                if (deal is null) continue;
                if (deal.IsWon == true) return;
                for (var attempt = 1; attempt <= 3; attempt++)
                {
                    var won = await _dealService.UpdateAsync(dealId, actor, organizationId, new UpdateDealRequest { IsWon = true }, ct);
                    if (won.IsSuccess)
                    {
                        await LogEventAsync(contract.Id, "deal_won", $"Deal \"{won.Value.Name}\" marked won", actor, null, null, null, ct);
                        return;
                    }
                    // Saved by someone else at this moment: read again and mark it won on top.
                    if (won.Error.Code != DomainErrors.Deal.Changed.Code)
                    {
                        await LogEventAsync(contract.Id, "deal_not_won", $"The deal could not be marked won: {won.Error.Description}", actor, null, null, null, ct);
                        return;
                    }
                }
                return;
            }
            _logger.LogWarning("Contract {ContractId} was countersigned, but its deal {DealId} is not there to mark won", contract.Id, dealId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Contract {ContractId} was countersigned, but its deal {DealId} could not be marked won", contract.Id, dealId);
        }
    }

    /// <summary>
    /// A countersigned membership contract is the club's yes: the application behind the
    /// contract's lead or deal is approved, once, as an approval by the person who countersigned,
    /// with that person's rights. Someone who may admit members (club.members) makes the member;
    /// the dues and initiation fee are set up only if they may also handle money (money.manage),
    /// and left pending otherwise. A countersignature by someone who may not admit members (a
    /// sales rep) admits nobody. A contract with no application behind it (private dining, say)
    /// admits nobody either.
    /// </summary>
    /// <remarks>
    /// The contract is executed whatever happens here: a refusal (a tier no longer on sale, say)
    /// leaves the application open for a reviewer to approve, and is written on the contract's
    /// trail rather than undoing a signature both parties have given.
    /// </remarks>
    private async Task AdmitMemberAsync(Contract contract, Guid userId, CancellationToken ct)
    {
        if (_admissions == null) return;
        try
        {
            // A private event's contract hires the club's spaces; it is not a membership, so it
            // admits nobody, even when the deal's contact has a membership application open.
            if (_privateEvents != null && await _privateEvents.IsPrivateEventContractAsync(contract.OrganizationId, contract.Id, ct)) return;
            var admitted = await _admissions.AdmitForContractAsync(contract.OrganizationId, contract.Id, contract.LeadId, contract.DealId, userId, ct);
            foreach (var result in admitted)
                await LogEventAsync(contract.Id, "member_admitted",
                    $"Membership application approved: {result.MemberName} is a member", userId, null, null, null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Contract {ContractId} was countersigned but its membership application could not be approved", contract.Id);
        }
    }

    /// <summary>
    /// A countersigned private event contract confirms its event (IPrivateEventContracts). The
    /// contract is executed whatever happens here: a failure is logged, and staff confirm the
    /// event by hand.
    /// </summary>
    private async Task ConfirmPrivateEventAsync(Contract contract, CancellationToken ct)
    {
        if (_privateEvents == null) return;
        try
        {
            await _privateEvents.ContractCountersignedAsync(contract.OrganizationId, contract.Id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Contract {ContractId} was countersigned, but its private event could not be confirmed", contract.Id);
        }
    }

    /// <summary>
    /// The paid deposit put on the account of the member the countersignature admitted. The
    /// contract is executed whatever happens here: a failure is logged (the deposit stays paid,
    /// and Stripe's next word on the payment or a reviewer's approval puts it on the account)
    /// rather than turning a signature both parties have given into an error, which also
    /// skipped the executed copies and the workspace's rules.
    /// </summary>
    private async Task SettleDepositAsync(Contract contract, Guid userId, CancellationToken ct)
    {
        if (_deposits == null) return;
        try
        {
            await _deposits.SettleAsync(contract.OrganizationId, contract.Id, userId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Contract {ContractId} was countersigned, but its deposit could not be put on the member's account", contract.Id);
        }
    }

    /// <summary>
    /// A declined or voided contract's deposit, closed (see IContractDeposits.CloseAsync). The
    /// contract is closed whatever happens here: a deposit left open cannot be paid on a closed
    /// contract anyway, so a failure is logged rather than reported as a failed decline or void.
    /// </summary>
    private async Task CloseDepositAsync(Contract contract, CancellationToken ct)
    {
        if (_deposits == null) return;
        try
        {
            await _deposits.CloseAsync(contract, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Contract {ContractId} was closed, but its deposit could not be closed with it", contract.Id);
        }
    }

    public async Task<Result<bool>> ResendExecutedCopyAsync(
        Guid contractId, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
        if (contract is null) return Result.Failure<bool>(DomainErrors.Contract.NotFound);
        if (contract.Status != ContractStatuses.Countersigned)
            return Result.Failure<bool>(DomainErrors.Contract.NotAllowedInThisState);
        // Its copy is the one uploaded, not a document rendered here, and it was never emailed.
        if (contract.SignedCopyAttachmentId != null)
            return Result.Failure<bool>(DomainErrors.Contract.SignedElsewhere);

        var sent = await SendExecutedCopiesAsync(contract, userId, ct);
        return Result.Success(sent);
    }

    /// <summary>
    /// Emails the executed contract to both parties.
    /// </summary>
    /// <remarks>
    /// <see cref="Contract.ExecutedCopySentAtUtc"/> is stamped only when BOTH
    /// messages went. A half-delivered execution is not a delivered one, and
    /// leaving the stamp null is what makes the retry button meaningful.
    /// </remarks>
    private async Task<bool> SendExecutedCopiesAsync(Contract contract, Guid userId, CancellationToken ct)
    {
        var org = await _organizations.GetByIdAsync(contract.OrganizationId, ct);
        var orgName = org?.Name ?? "";
        var block = BuildSignatureBlock(contract, orgName);

        // Rendered once and attached to both messages, so the two parties are
        // demonstrably holding the same file.
        var document = DocumentAttachment(contract, orgName);

        // The counterparty's copy in their language; ours in the one we chose for the app, and
        // in theirs when we never chose. The contract and its signature record are the same in both.
        var language = await _contracts.LanguageOfAsync(contract, ct);
        var toClient = await _email.SendExecutedContractEmailAsync(
            contract.CounterpartyEmail, contract.CounterpartyName,
            orgName, contract.Title, contract.Body, block, language, document, ct);

        var us = await _users.GetByIdAsync(userId, ct);
        var toUs = false;
        if (us is not null && !string.IsNullOrWhiteSpace(us.Email))
        {
            toUs = await _email.SendExecutedContractEmailAsync(
                us.Email, us.Name ?? "", orgName, contract.Title, contract.Body, block,
                AppLanguages.Normalise(us.Language) ?? language, document, ct);
        }

        var both = toClient && toUs;
        if (both)
        {
            contract.ExecutedCopySentAtUtc = DateTime.UtcNow;
            if (!await _contracts.UpdateAsync(contract, ct))
            {
                // The copies DID go. Only the stamp is lost, which makes the retry
                // button offer itself again — an extra copy, not a missing one.
                _logger.LogWarning(
                    "Contract {ContractId} copies were sent but the stamp was lost to a concurrent change",
                    contract.Id);
            }
        }

        await LogEventAsync(contract.Id, "emailed",
            both
                ? $"Executed copy sent to {contract.CounterpartyEmail} and {us?.Email}"
                : $"Executed copy could NOT be sent to all parties (counterparty: {(toClient ? "sent" : "failed")}, us: {(toUs ? "sent" : "failed")})",
            userId, null, null, null, ct);

        if (!both)
        {
            _logger.LogWarning(
                "Contract {ContractId} is executed but the copy was not delivered to every party", contract.Id);
        }
        return both;
    }

    /// <summary>
    /// The signature record that travels with the executed contract.
    /// </summary>
    /// <remarks>
    /// This, not the typed names on their own, is what makes a simple electronic
    /// signature worth anything: who signed, when, and the hash of the exact text
    /// they were shown. The hash is the tamper-evidence — a recipient can be told
    /// what it was without needing access to the database.
    /// </remarks>
    private static string BuildSignatureBlock(Contract contract, string orgName)
    {
        var lines = new List<string> { "SIGNATURE RECORD", "" };

        lines.Add($"Counterparty : {contract.ClientSignatureName}");
        lines.Add($"Signed       : {Fmt(contract.ClientSignedAtUtc)}");
        if (!string.IsNullOrWhiteSpace(contract.ClientSignatureIp))
            lines.Add($"From         : {contract.ClientSignatureIp}");
        lines.Add("");
        lines.Add($"{(string.IsNullOrWhiteSpace(orgName) ? "Counterparty 2" : orgName),-13}: {contract.CounterSignatureName}");
        lines.Add($"Signed       : {Fmt(contract.CounterSignedAtUtc)}");
        lines.Add("");
        lines.Add($"Document hash: {contract.BodyHashAtSend ?? "(not recorded)"}");
        lines.Add("");
        lines.Add("This is a simple electronic signature: a typed name recorded with its");
        lines.Add("timestamp, origin and a hash of the exact text signed. It is not a");
        lines.Add("qualified electronic signature under ZertES or eIDAS.");

        return string.Join('\n', lines);

        static string Fmt(DateTime? at) =>
            at is null ? "(not signed)" : at.Value.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");
    }

    private async Task NotifyOwnerOfSignatureAsync(Contract contract, CancellationToken ct)
    {
        var owner = await _users.GetByIdAsync(contract.CreatedByUserId, ct);
        if (owner is null || string.IsNullOrWhiteSpace(owner.Email)) return;

        // A contract can exist without a lead (a deal-only contract), and
        // interpolating a null Guid produced "https://host/leads/" — which the
        // router resolves to the leads LIST, so the one link in a "they have
        // signed, come and countersign" email went nowhere useful.
        var url = BuildAppUrl(
            contract.LeadId is { } leadId ? $"/leads/{leadId}"
            : contract.DealId is { } dealId ? $"/deals/{dealId}"
            : "/leads");
        var sent = await _email.SendContractSignedNotificationAsync(
            owner.Email, owner.Name ?? "", contract.CounterpartyName, contract.Title, url, ct);

        if (!sent)
        {
            // Not fatal — the CRM shows the state anyway — but it must not pass
            // silently, because the countersignature is now waiting on someone who
            // has not been told.
            _logger.LogWarning(
                "Contract {ContractId} was signed but {Email} could not be notified", contract.Id, owner.Email);
        }
    }

    public async Task<Result<ContractDocument>> GetDocumentAsync(
        Guid contractId, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
        if (contract is null) return Result.Failure<ContractDocument>(DomainErrors.Contract.NotFound);

        // Signed outside CadenceE: its document is the signed copy that was uploaded.
        if (contract.SignedCopyAttachmentId is Guid copyId)
        {
            var copy = _attachmentFiles == null ? null : await _attachmentFiles.GetWithContentAsync(copyId, ct);
            return copy == null || copy.OrganizationId != organizationId
                ? Result.Failure<ContractDocument>(DomainErrors.Contract.DocumentUnavailable)
                : Result.Success(new ContractDocument(copy.FileName, copy.ContentType, copy.Content));
        }

        var org = await _organizations.GetByIdAsync(organizationId, ct);
        return Document(contract, org?.Name ?? "");
    }

    public async Task<Result<ContractDocument>> GetDocumentByTokenAsync(
        string rawToken, CancellationToken ct = default)
    {
        var (contract, error) = await ResolveTokenAsync(rawToken, ct);
        if (contract is null) return Result.Failure<ContractDocument>(error);
        using var acting = ActFor(contract);

        var org = await _organizations.GetByIdAsync(contract.OrganizationId, ct);
        return Document(contract, org?.Name ?? "");
    }

    /// <summary>Wraps the rendered document, or reports that it could not be made.</summary>
    private Result<ContractDocument> Document(Contract contract, string orgName)
    {
        var rendered = RenderDocument(contract, orgName);
        return rendered is null
            // Reported rather than returning an empty file: a browser handed zero
            // bytes named ".pdf" shows a broken document with no explanation.
            ? Result.Failure<ContractDocument>(DomainErrors.Contract.DocumentUnavailable)
            : Result.Success(new ContractDocument(
                DocumentFileName(contract), "application/pdf", rendered.Bytes));
    }

    /// <summary>
    /// Shortens the signing link's life once the contract is finished.
    /// </summary>
    /// <remarks>
    /// Never EXTENDS it: a link that was about to expire in an hour must not gain a
    /// week because the contract was countersigned. Only ever brings the expiry
    /// forward, and does nothing at all when there is no token left.
    /// </remarks>
    private void ExpireLinkSoon(Contract contract)
    {
        if (contract.SigningTokenHash is null) return;

        var cutoff = DateTime.UtcNow.Add(ContractSigningToken.GraceAfterCompletion);
        if (contract.SigningTokenExpiresAtUtc is null || contract.SigningTokenExpiresAtUtc > cutoff)
        {
            contract.SigningTokenExpiresAtUtc = cutoff;
            _logger.LogInformation(
                "Contract {ContractId} is finished; its signing link now expires at {At}",
                contract.Id, cutoff);
        }
    }

    /* ------------------------------------------------------ the document */

    /// <summary>
    /// The typeset copy of a contract, or null if it could not be produced.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Rendering is pure and in-memory, so the only way it fails is a defect. But a
    /// defect here must not be able to stop a contract being signed or sent — the
    /// plain text is the instrument, and the PDF is a copy of it. So this swallows
    /// and logs rather than throwing, and every caller treats null as "send it
    /// without the attachment".
    /// </para>
    /// <para>
    /// A document whose party names could not be carried by the encoding is logged
    /// as a warning and still sent: a copy with a substituted character is more use
    /// than no copy, and the plain text in the same email is exact.
    /// </para>
    /// </remarks>
    private ContractPdfResult? RenderDocument(Contract contract, string orgName)
    {
        try
        {
            var result = ContractPdf.Render(new ContractPdfRequest(
                contract.Title, contract.Body, orgName, contract.CounterpartyName,
                contract.Status,
                Reference: Reference(contract.Id),
                BodyHash: contract.BodyHashAtSend,
                // The contract's OWN last-changed time, not the clock. Passing
                // UtcNow made the same executed contract render different bytes on
                // every download and put whenever-you-clicked on the face of a
                // document that had not changed since it was signed. Two parties
                // comparing their copies would have found different dates on them.
                GeneratedAtUtc: contract.UpdatedAtUtc,
                ClientSignatureName: contract.ClientSignatureName,
                ClientSignedAtUtc: contract.ClientSignedAtUtc,
                ClientSignatureIp: contract.ClientSignatureIp,
                CounterSignatureName: contract.CounterSignatureName,
                CounterSignedAtUtc: contract.CounterSignedAtUtc,
                CounterSignatureIp: contract.CounterSignatureIp));

            if (result.UnrepresentableCharacters.Count > 0)
            {
                _logger.LogWarning(
                    "Contract {ContractId} PDF substituted {Count} character(s) the document "
                    + "encoding cannot carry: {Characters}. The emailed text is exact.",
                    contract.Id, result.UnrepresentableCharacters.Count,
                    string.Join(" ", result.UnrepresentableCharacters));
            }
            return result;
        }
        catch (Exception ex)
        {
            // Never fatal. Losing the attachment costs a nicety; failing the
            // countersignature because of it would cost the contract.
            _logger.LogError(ex, "Could not render the PDF for contract {ContractId}", contract.Id);
            return null;
        }
    }

    /// <summary>The document as an email attachment, or null.</summary>
    private EmailAttachment? DocumentAttachment(Contract contract, string orgName)
    {
        var rendered = RenderDocument(contract, orgName);
        return rendered is null
            ? null
            : new EmailAttachment(DocumentFileName(contract), "application/pdf", rendered.Bytes);
    }

    /// <summary>
    /// What the file is called when it lands in somebody's downloads folder.
    /// </summary>
    /// <remarks>
    /// Built from the title, the reference and the state, because "contract.pdf" in a
    /// folder of thirty contracts is worth nothing. Restricted to characters that are
    /// safe in a filename on every platform and in a Content-Disposition header —
    /// a quote or a semicolon in a contract title would otherwise let the title
    /// break out of the header.
    /// </remarks>
    public static string DocumentFileName(Contract contract)
    {
        // ASCII-folded FIRST. char.IsLetterOrDigit is true of an accented letter, so
        // building the stem straight from the title kept characters like "i-with-
        // diaeresis", which ASP.NET Core refuses in a Content-Disposition header —
        // turning every PDF download for an accented counterparty name into a 500.
        // Those names are most of them here.
        var stem = new string(WinAnsi.ToAsciiApprox(contract.Title).Trim()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray());
        while (stem.Contains("--", StringComparison.Ordinal)) stem = stem.Replace("--", "-");
        stem = stem.Trim('-');
        if (stem.Length > 60) stem = stem[..60].TrimEnd('-');
        if (stem.Length == 0) stem = "Contract";

        var state = contract.Status == ContractStatuses.Countersigned ? "signed" : contract.Status;
        return $"{stem}-{Reference(contract.Id)}-{state}.pdf";
    }

    /// <summary>A short, quotable reference for a contract. The first block of its id.</summary>
    public static string Reference(Guid id) => id.ToString("N")[..8].ToUpperInvariant();

    /* ------------------------------------------------------------- voiding */

    public async Task<Result<ContractDto>> VoidAsync(
        Guid contractId, Guid userId, Guid organizationId, string? reason, CancellationToken ct = default)
    {
        var contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
        if (contract is null) return Result.Failure<ContractDto>(DomainErrors.Contract.NotFound);
        if (!ContractStateMachine.Can(contract.Status, ContractActions.Void))
            return Result.Failure<ContractDto>(DomainErrors.Contract.NotAllowedInThisState);

        contract.Status = ContractStatuses.Voided;
        contract.ClosedReason = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim();
        // The link dies with it, so a stale copy in an inbox cannot be signed.
        contract.SigningTokenHash = null;
        contract.SigningTokenExpiresAtUtc = null;
        contract.UpdatedAtUtc = DateTime.UtcNow;
        // Refusing here is what stops a void REPORTING success while a concurrent
        // signature writes the killed token straight back.
        if (!await _contracts.UpdateAsync(contract, ct))
            return Result.Failure<ContractDto>(DomainErrors.Contract.ChangedByAnother);

        await LogEventAsync(contract.Id, "voided", contract.ClosedReason ?? "Voided", userId, null, null, null, ct);
        // A deposit not paid yet can no longer be paid; one already paid stays, to be paid back.
        await CloseDepositAsync(contract, ct);
        // Deliberately no pipeline effect: voiding is our decision, not the
        // customer's, and recording it against them would corrupt the drop-off report.
        return Result.Success(await ToDtoAsync(contract, ct));
    }

    /* ---------------------------------------------------------- read paths */

    public async Task<Result<ContractDto>> GetAsync(Guid contractId, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var contract = await _contracts.GetByIdAsync(contractId, userId, organizationId, ct);
        if (contract is null) return Result.Failure<ContractDto>(DomainErrors.Contract.NotFound);
        return Result.Success(await ToDtoAsync(contract, ct));
    }

    public async Task<IReadOnlyList<ContractDto>> ListForLeadAsync(
        Guid leadId, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var list = await _contracts.GetForLeadAsync(leadId, userId, organizationId, ct);
        var dtos = new List<ContractDto>(list.Count);
        foreach (var c in list) dtos.Add(await ToDtoAsync(c, ct));
        return dtos;
    }

    public async Task<Result<IReadOnlyList<ContractDto>>> ListForDealAsync(
        Guid dealId, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        // As visible as the deal: a private deal's contracts are not listed to someone who may
        // not open the deal itself.
        if (_deals != null && await _deals.GetByIdAsync(dealId, userId, organizationId, ct) is null)
            return Result.Failure<IReadOnlyList<ContractDto>>(DomainErrors.Contract.DealNotFound);
        var list = await _contracts.GetForDealAsync(dealId, userId, organizationId, ct);
        var dtos = new List<ContractDto>(list.Count);
        foreach (var c in list) dtos.Add(await ToDtoAsync(c, ct));
        return Result.Success<IReadOnlyList<ContractDto>>(dtos);
    }

    /* -------------------------------------------------------------- shared */

    /// <summary>
    /// Resolves a raw signing token to its contract, or the reason it will not.
    /// </summary>
    /// <remarks>
    /// The token is hashed and looked up by hash, so the raw value is never
    /// compared in application code and a leaked row cannot be replayed. An
    /// unknown token and a malformed one are given the SAME answer, so the
    /// endpoint cannot be used to discover which tokens exist.
    /// </remarks>
    private async Task<(Contract? Contract, Error Error)> ResolveTokenAsync(string rawToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return (null, DomainErrors.Contract.LinkInvalid);

        var hash = ContractSigningToken.HashRawToken(rawToken.Trim());
        var contract = await _contracts.GetBySigningTokenHashAsync(hash, ct);
        if (contract is null) return (null, DomainErrors.Contract.LinkInvalid);

        if (contract.SigningTokenExpiresAtUtc is null || contract.SigningTokenExpiresAtUtc < DateTime.UtcNow)
        {
            return (null, DomainErrors.Contract.LinkExpired);
        }
        return (contract, Error.None);
    }

    private static IReadOnlyList<string> UnresolvedIn(string body)
        // Anything still in {{field}} form after a merge is by definition unfilled.
        => ContractTemplate.FieldsUsed(body);

    /// <summary>
    /// Writes the pipeline consequence of the contract's current status onto its lead.
    /// </summary>
    /// <remarks>
    /// The pipeline is a JSON blob the frontend owns, so this merges into it by key
    /// rather than replacing it — anything else would wipe the outreach and meeting
    /// phases the moment a contract was sent. The lead's status then follows on the
    /// server: often nobody has the lead open when a counterparty signs or declines.
    /// </remarks>
    private async Task ApplyPipelineEffectAsync(Contract contract, Guid userId, Guid organizationId, Guid? changedByUserId, CancellationToken ct)
    {
        if (contract.LeadId is null) return;

        var effect = PipelineEffectFor(contract.Status);
        if (effect.Count == 0) return;

        // A lead saved by someone else between the read and the save below refuses the save
        // (see IVersioned). The contract has already moved on and its email may have gone,
        // so the steps are merged into the newer copy instead of failing the request.
        for (var attempt = 1; ; attempt++)
        {
            var lead = await _leads.GetByIdAsync(contract.LeadId.Value, userId, organizationId, ct);
            if (lead is null) return;

            JsonObject state;
            try
            {
                state = string.IsNullOrWhiteSpace(lead.PipelineState)
                    ? new JsonObject()
                    : JsonNode.Parse(lead.PipelineState!)?.AsObject() ?? new JsonObject();
            }
            catch (JsonException)
            {
                // A corrupt blob must not stop the contract flow, and must not be
                // silently replaced either — start fresh but say so.
                _logger.LogWarning("Lead {LeadId} has unparseable pipelineState; starting a fresh object", lead.Id);
                state = new JsonObject();
            }

            foreach (var (key, value) in effect) state[key] = value;

            lead.PipelineState = state.ToJsonString();
            try
            {
                await _statusSync.SaveAsync(lead, userId, organizationId, changedByUserId, ct);
            }
            catch (ConcurrencyConflictException) when (attempt < 3)
            {
                continue;
            }
            _logger.LogInformation(
                "Contract {ContractId} advanced lead {LeadId} pipeline: {Keys}",
                contract.Id, lead.Id, string.Join(", ", effect.Keys));
            return;
        }
    }

    /// <summary>
    /// Mirrors <c>pipelineEffect</c> in <c>contractLifecycle.ts</c>.
    /// </summary>
    private static Dictionary<string, string> PipelineEffectFor(string status)
    {
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        return status switch
        {
            // `contractSigned: pending` matters as much as the other two. Without
            // it, a lead whose first contract was declined kept `contractSigned:
            // "no"` forever: sending a replacement wrote only the phase-3 keys, so
            // the lead went on reading "Contract declined" and Lost while a live
            // signing link was out with the counterparty.
            ContractStatuses.Sent => new()
            {
                ["contractStatus"] = "yes",
                ["contractSentDate"] = today,
                ["contractSigned"] = "pending",
            },
            ContractStatuses.Countersigned => new() { ["contractSigned"] = "yes", ["signatureDate"] = today },
            ContractStatuses.Declined => new() { ["contractSigned"] = "no" },
            // Voided writes nothing: our decision, not theirs.
            _ => new(),
        };
    }

    private string BuildAppUrl(string path)
    {
        var b = (_emailSettings.FrontendBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        return b.Length == 0 ? path : b + path;
    }

    private string BuildSigningUrl(string rawToken) => BuildAppUrl($"/sign/{rawToken}");

    private async Task LogEventAsync(
        Guid contractId, string type, string? detail, Guid? actorUserId,
        string? actorLabel, string? ip, string? userAgent, CancellationToken ct)
    {
        await _contracts.AddEventAsync(new ContractEvent
        {
            Id = Guid.NewGuid(),
            ContractId = contractId,
            Type = type,
            Detail = detail,
            ActorUserId = actorUserId,
            ActorLabel = actorLabel,
            Ip = ip,
            UserAgent = userAgent,
            AtUtc = DateTime.UtcNow,
        }, ct);
    }

    private async Task<ContractDto> ToDtoAsync(Contract c, CancellationToken ct)
    {
        var events = await _contracts.GetEventsAsync(c.Id, ct);
        return new ContractDto(
            c.Id, c.LeadId, c.DealId, c.Status, c.Title, c.Body,
            c.CounterpartyName, c.CounterpartyEmail,
            Utc(c.CreatedAtUtc), Utc(c.UpdatedAtUtc), Utc(c.SentAtUtc), Utc(c.FirstViewedAtUtc),
            c.ClientSignatureName, Utc(c.ClientSignedAtUtc),
            c.CounterSignatureName, Utc(c.CounterSignedAtUtc),
            Utc(c.ExecutedCopySentAtUtc), c.ClosedReason,
            ContractStateMachine.AllowedActions(c.Status),
            UnresolvedIn(c.Body),
            // Always null on a read. The raw token is never stored, so a signing URL
            // can only be produced by the call that minted it — SendAsync attaches
            // it with `dto with { SigningUrl = ... }`.
            null,
            Utc(c.SigningTokenExpiresAtUtc),
            BodyMatchesHash(c),
            events.Select(e => new ContractEventDto(e.Id, e.Type, e.Detail, e.ActorLabel, Utc(e.AtUtc))).ToList(),
            c.MembershipTier,
            c.DepositAmount,
            c.DepositCurrency,
            _deposits == null || c.DepositAmount == null ? null : (await _deposits.ForContractsAsync(c.OrganizationId, [c.Id], ct)).GetValueOrDefault(c.Id),
            c.SignedCopyAttachmentId != null);
    }

    /// <summary>
    /// Stamps a timestamp as UTC on the way out.
    /// </summary>
    /// <remarks>
    /// Every DateTime on Contract is a plain <c>datetime2</c> with no value
    /// converter, so SqlClient hands them back with <c>DateTimeKind.Unspecified</c>
    /// — and System.Text.Json serialises Unspecified WITHOUT a trailing Z. So the
    /// response to the call that minted a value was correct, because it was still
    /// the in-memory <c>DateTime.UtcNow</c>, and every later GET of the same
    /// contract was silently offset by the browser's timezone. On a signature
    /// timestamp that is not cosmetic.
    ///
    /// The columns are all named <c>...AtUtc</c> and only ever written from
    /// <c>DateTime.UtcNow</c>, so the Kind is a fact being restored, not asserted.
    /// </remarks>
    private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);

    private static DateTime? Utc(DateTime? at)
        => at is null ? null : DateTime.SpecifyKind(at.Value, DateTimeKind.Utc);

    /// <summary>
    /// Whether the stored body still hashes to what was frozen at send.
    /// </summary>
    /// <remarks>
    /// True for a contract never sent, because there is nothing to disagree with
    /// yet. The state machine forbids editing after send, so a false here means the
    /// text was changed from outside the application — a support script, a data
    /// fix, a partial restore. Printing the frozen hash to both parties as
    /// tamper-evidence while never once comparing it is decoration; this is the
    /// comparison.
    /// </remarks>
    private static bool BodyMatchesHash(Contract c)
        => c.BodyHashAtSend is null
            || ContractSigningToken.HashBody(c.Body) == c.BodyHashAtSend;


    private async Task<PublicContractDto> ToPublicDtoAsync(Contract c, CancellationToken ct)
    {
        var org = await _organizations.GetByIdAsync(c.OrganizationId, ct);
        var canSign = ContractStateMachine.Can(c.Status, ContractActions.ClientSign);
        var blocked = canSign
            ? null
            : c.Status switch
            {
                ContractStatuses.SignedByClient => "You have already signed this contract.",
                ContractStatuses.Countersigned => "This contract is fully signed by both parties.",
                ContractStatuses.Declined => "This contract was declined.",
                ContractStatuses.Voided => "This contract was withdrawn.",
                ContractStatuses.Draft => "This contract has not been sent yet.",
                _ => "This contract can no longer be signed.",
            };

        return new PublicContractDto(
            c.Status, c.Title, c.Body, c.CounterpartyName, org?.Name ?? "",
            Utc(c.SentAtUtc), c.ClientSignatureName, Utc(c.ClientSignedAtUtc),
            c.CounterSignatureName, Utc(c.CounterSignedAtUtc),
            Utc(c.ExecutedCopySentAtUtc), canSign, blocked,
            _deposits == null ? null : await _deposits.PublicAsync(c, ct),
            c.MembershipTier);
    }

    /* ------------------------------------------- the deposit, for the signer */

    public async Task<Result<CheckoutStartedDto>> StartDepositCheckoutAsync(string rawToken, CancellationToken ct = default)
    {
        var (contract, error) = await ResolveTokenAsync(rawToken, ct);
        if (contract is null) return Result.Failure<CheckoutStartedDto>(error);
        using var acting = ActFor(contract);
        if (_deposits == null) return Result.Failure<CheckoutStartedDto>(DomainErrors.ContractDeposit.NotAsked);
        // Stripe sends the signer back to the page they paid from.
        return await _deposits.StartCheckoutAsync(contract, BuildSigningUrl(rawToken.Trim()), ct);
    }

    public async Task<Result<ContractDocument>> GetDepositQrBillByTokenAsync(string rawToken, string? language, CancellationToken ct = default)
    {
        var (contract, error) = await ResolveTokenAsync(rawToken, ct);
        if (contract is null) return Result.Failure<ContractDocument>(error);
        using var acting = ActFor(contract);
        if (_deposits == null) return Result.Failure<ContractDocument>(DomainErrors.ContractDeposit.NotAsked);
        return await _deposits.QrBillAsync(contract, language, ct);
    }
}
