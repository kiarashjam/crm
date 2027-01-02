using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <param name="BillingLapsedAtUtc">When the club's billing lapsed the member for a charge left unpaid; none otherwise.</param>
/// <param name="ContactId">The member's CRM contact, when they are linked to one.</param>
/// <param name="LeadId">The lead they came in as, when they joined through the sales pipeline.</param>
/// <param name="PreferredLanguage">The language the club writes to them in ("en", "de", "fr"); null is English.</param>
public record MemberDto(
    Guid Id, string FirstName, string LastName, string Email, string? Phone,
    string Tier, string Status, DateTime JoinedAtUtc, DateTime RenewsAtUtc,
    decimal DuesAmount, string DuesFrequency, decimal HouseAccountBalance, string? Notes,
    DateTime? BillingLapsedAtUtc = null, Guid? ContactId = null, Guid? LeadId = null,
    DateTime? StartsOnUtc = null, bool StartUndetermined = false, Guid? DealId = null,
    string? PreferredLanguage = null);

/// <summary>
/// A member to add, or the fields of one to change. On a change a field left out is
/// kept, and the phone and notes are cleared when sent as null.
/// </summary>
public class MemberWriteRequest : IMergePatchRequest
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Tier { get; set; }
    public string? Status { get; set; }
    public DateTime? JoinedAtUtc { get; set; }
    public DateTime? RenewsAtUtc { get; set; }
    public decimal? DuesAmount { get; set; }
    public string? DuesFrequency { get; set; }
    public decimal? HouseAccountBalance { get; set; }
    public string? Notes { get; set; }

    /// <summary>
    /// On adding a member: start their dues subscription, for their dues (their tier's
    /// unless others are given), with its first period starting today. Money, so it takes
    /// money.manage on top of managing members.
    /// </summary>
    public bool? StartDues { get; set; }

    /// <summary>On adding a member: charge their tier's initiation fee to their account. Money, so it takes money.manage.</summary>
    public bool? ChargeInitiationFee { get; set; }

    /// <summary>The member's CRM contact and the lead they came in as, in this workspace; sent as null, the link is taken off.</summary>
    public Guid? ContactId { get; set; }
    public Guid? LeadId { get; set; }

    /// <summary>When the membership starts. Sent as null, it is taken off.</summary>
    public DateTime? StartsOnUtc { get; set; }

    /// <summary>The start is still to be decided. Setting a start date clears it.</summary>
    public bool? StartUndetermined { get; set; }

    /// <summary>
    /// The language the club writes to the member in: "en", "de" or "fr". Sent as null, it is
    /// cleared, and the member is written to in English again.
    /// </summary>
    public string? PreferredLanguage { get; set; }

    /// <summary>
    /// On adding a member: "import" for a row of a members file, someone the club already
    /// has rather than someone joining now. Such a member sets off no "When a member is
    /// added" automations: the import page adds its rows one by one through this endpoint,
    /// and a club moving its list of 800 members over would otherwise send 800 welcome
    /// emails and make 800 tasks, as lead imports did before they were marked.
    /// </summary>
    [System.ComponentModel.DataAnnotations.RegularExpression("(?i)^import$", ErrorMessage = "Origin can only be \"import\"")]
    public string? Origin { get; set; }

    /// <summary>True when this member comes from an import.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsImport => string.Equals(Origin?.Trim(), "import", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    [System.Text.Json.Serialization.JsonIgnore]
    public ISet<string> NullsSent { get; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>The member to fold into the one named in the route.</summary>
public record MergeMembersRequest(Guid OtherMemberId);

public record VisitDto(
    Guid Id, Guid MemberId, string MemberName, string MemberTier, string Venue,
    DateTime VisitedAtUtc, int GuestCount, int PointsAwarded, string? Notes);

public class VisitWriteRequest
{
    public Guid MemberId { get; set; }
    public string? Venue { get; set; }
    public int GuestCount { get; set; }

    /// <summary>
    /// Not read. The points a visit earns are the club's settings (the venue's points times
    /// the member's tier multiplier), worked out here; an older screen still sends a figure.
    /// </summary>
    public int? PointsAwarded { get; set; }

    /// <summary>False for a visit that earns no points (a staff guest, say); it earns them when left out.</summary>
    public bool? AwardPoints { get; set; }

    public string? Notes { get; set; }
}

public record LoyaltyEntryDto(
    Guid Id, Guid MemberId, string MemberName, string Kind, string Reason, int Points, string? Note, DateTime CreatedAtUtc);

public class LoyaltyWriteRequest
{
    public Guid MemberId { get; set; }
    public string? MemberName { get; set; }
    public string? Kind { get; set; }
    public string? Reason { get; set; }
    public int Points { get; set; }
    public string? Note { get; set; }
}

public interface IClubRepository
{
    Task<IReadOnlyList<ClubMember>> MembersAsync(Guid? organizationId, CancellationToken ct = default);
    Task<ClubMember?> MemberAsync(Guid id, Guid? organizationId, CancellationToken ct = default);

    /// <summary>When the person with this address was erased at their request, if they were.</summary>
    Task<DateTime?> ErasedAtAsync(Guid? organizationId, string email, CancellationToken ct = default) => Task.FromResult<DateTime?>(null);
    Task SaveMemberAsync(ClubMember member, CancellationToken ct = default);
    Task<bool> DeleteMemberAsync(Guid id, Guid? organizationId, CancellationToken ct = default);

    /// <summary>The member's name and household when they are the primary of a household with others in it; null otherwise.</summary>
    Task<(string Member, string Household)?> PrimaryOfHouseholdAsync(Guid memberId, Guid? organizationId, CancellationToken ct = default);
    /// <summary>
    /// Folds <paramref name="dropId"/> into <paramref name="keepId"/>: visits, loyalty points
    /// and every club record that names the member move to the member kept, the house
    /// accounts add up, empty fields are filled, and the duplicate is deleted.
    /// </summary>
    Task<bool> MergeMembersAsync(Guid keepId, Guid dropId, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<ClubVisit>> VisitsAsync(Guid? organizationId, CancellationToken ct = default);

    /// <summary>Saves a visit and the points it earned (when it earned any) together, in one save.</summary>
    Task AddVisitAsync(ClubVisit visit, LoyaltyLedgerEntry? earned = null, CancellationToken ct = default);
    Task<ClubVisit?> VisitAsync(Guid id, Guid? organizationId, CancellationToken ct = default);

    /// <summary>Deletes a visit and the points saved with it (<see cref="AddVisitAsync"/>), in one save.</summary>
    Task TakeBackVisitAsync(ClubVisit visit, CancellationToken ct = default);
    Task<bool> DeleteVisitAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<LoyaltyLedgerEntry>> LedgerAsync(Guid? organizationId, CancellationToken ct = default);
    Task AddLedgerAsync(LoyaltyLedgerEntry entry, CancellationToken ct = default);
    Task<bool> DeleteLedgerAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
}

public interface IClubService
{
    /// <param name="filter">The members' tags and custom fields the list asks for; null or empty for every member.</param>
    Task<IReadOnlyList<MemberDto>> MembersAsync(Guid userId, Guid? organizationId, CancellationToken ct = default, FlexFilter? filter = null);
    Task<Result<MemberDto>> CreateMemberAsync(Guid userId, Guid? organizationId, MemberWriteRequest request, CancellationToken ct = default);
    Task<Result<MemberDto>> UpdateMemberAsync(Guid id, Guid? organizationId, MemberWriteRequest request, CancellationToken ct = default);
    Task<Result> DeleteMemberAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<Result> MergeMembersAsync(Guid keepId, Guid dropId, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<VisitDto>> VisitsAsync(Guid? organizationId, CancellationToken ct = default);
    Task<Result<VisitDto>> CheckInAsync(Guid? organizationId, VisitWriteRequest request, CancellationToken ct = default);

    /// <summary>What <see cref="CheckInAsync"/> would lead to: the venue as the settings write it, and the points the visit earns. Nothing is saved.</summary>
    Task<Result<Foreseen>> ForeseeCheckInAsync(Guid? organizationId, VisitWriteRequest request, CancellationToken ct = default);

    /// <summary>The club's venues: those its settings give points for.</summary>
    Task<IReadOnlyList<string>> VenuesAsync(Guid? organizationId, CancellationToken ct = default);

    /// <summary>Takes a check-in of the last day back, with the points it earned, as if it had not been made. Deleting a visit leaves the member their points.</summary>
    Task<Result<VisitDto>> TakeBackCheckInAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<Result<Foreseen>> ForeseeTakeBackAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<Result> DeleteVisitAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<LoyaltyEntryDto>> LedgerAsync(Guid? organizationId, CancellationToken ct = default);
    Task<Result<LoyaltyEntryDto>> AddLedgerAsync(Guid? organizationId, LoyaltyWriteRequest request, CancellationToken ct = default);
    Task<Result> DeleteLedgerAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
}

public sealed class ClubService : IClubService
{
    private readonly IClubRepository _club;
    private readonly IClubLedger _ledger;
    private readonly IPermissionService _permissions;
    private readonly ICurrentUserService _user;
    private readonly IClubCatalog _catalog;
    private readonly IClubRules _rules;
    private readonly IWorkspaceRecords? _records;
    private readonly IAutomationEngine? _automations;
    private readonly IRecordFlexQuery? _flex;

    public ClubService(IClubRepository club, IClubLedger ledger, IPermissionService permissions, ICurrentUserService user,
        IClubCatalog catalog, IClubRules rules, IWorkspaceRecords? records = null, IAutomationEngine? automations = null,
        IRecordFlexQuery? flex = null)
    {
        _flex = flex;
        _automations = automations;
        _club = club;
        _ledger = ledger;
        _permissions = permissions;
        _user = user;
        _catalog = catalog;
        _rules = rules;
        _records = records;
    }

    /// <summary>
    /// A contact or lead a member is linked to has to be in the member's workspace, by the rule
    /// everything else reads them by: an id from elsewhere would show another workspace's name.
    /// </summary>
    private async Task<Error?> LinksRefusedAsync(Guid userId, Guid? organizationId, MemberWriteRequest request, CancellationToken ct)
    {
        if (_records == null || (request.ContactId == null && request.LeadId == null)) return null;
        var checkedLinks = await _records.CheckLinksAsync(userId, organizationId, new RecordLinks { ContactId = request.ContactId, LeadId = request.LeadId }, ct);
        return checkedLinks.IsSuccess ? null : checkedLinks.Error;
    }

    /// <remarks>
    /// The house balance is worked out from the ledger, each member's entries added up, so
    /// the list shows what the statement and the member's account say.
    /// </remarks>
    public async Task<IReadOnlyList<MemberDto>> MembersAsync(Guid userId, Guid? organizationId, CancellationToken ct = default, FlexFilter? filter = null)
    {
        IEnumerable<ClubMember> rows = await _club.MembersAsync(organizationId, ct);
        // Narrowed by their tags and custom fields in the database, as the other lists are.
        if (filter != null && _flex != null && await _flex.MatchingAsync(RecordTypes.Member, filter, ct) is { } matching)
            rows = rows.Where(m => matching.Contains(m.Id));
        var balances = await _ledger.BalancesAsync(organizationId, null, ct);
        return rows.Select(m => ToDto(m, balances.GetValueOrDefault(m.Id))).OrderBy(m => m.LastName).ToList();
    }

    public async Task<Result<MemberDto>> CreateMemberAsync(Guid userId, Guid? organizationId, MemberWriteRequest request, CancellationToken ct = default)
    {
        var first = (request.FirstName ?? "").Trim();
        var last = (request.LastName ?? "").Trim();
        var email = (request.Email ?? "").Trim();
        if (first.Length == 0 || last.Length == 0 || email.Length == 0)
            return new Error("Member.NameRequired", "A member needs a first name, a last name, and an email.");
        if (MemberTooLong(request) is { } tooLong) return tooLong;
        if (!AppLanguages.IsValidChoice(request.PreferredLanguage)) return LanguageInvalid;
        if (request.DuesAmount < 0 || request.HouseAccountBalance is < -MaxMoney or > MaxMoney || request.DuesAmount > MaxMoney)
            return MoneyInvalid;
        if (await LinksRefusedAsync(userId, organizationId, request, ct) is { } badLink) return badLink;
        // Someone erased at their request is not added back by a member import or by hand
        // without anyone noticing; staff told the person wants to rejoin lift the address first.
        if (await _club.ErasedAtAsync(organizationId, email, ct) is DateTime erasedOn)
            return new Error("Member.AddressErased.Conflict",
                $"{email} belongs to a person erased at their request on {erasedOn.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}. " +
                "If they asked to come back, lift the address from the suppression list (Settings, Email) first.");
        var opening = request.HouseAccountBalance ?? 0;
        var startDues = request.StartDues == true;
        var chargeFee = request.ChargeInitiationFee == true;
        if ((opening != 0 || startDues || chargeFee) && await MayNotHandleMoneyAsync(organizationId, ct) is { } refused) return refused;

        // The tier is one of the club's, and the dues a new member starts with are their
        // tier's in the price catalogue. They were a table in the browser, and the server
        // took any tier name and any dues it was sent.
        var tiers = await _catalog.TiersAsync(organizationId, ct);
        var tierName = request.Tier?.Trim();
        CatalogItemDto? tier;
        if (string.IsNullOrEmpty(tierName))
        {
            tier = tiers.FirstOrDefault(t => t.IsActive);
        }
        else
        {
            tier = tiers.FirstOrDefault(t => string.Equals(t.Name, tierName, StringComparison.OrdinalIgnoreCase));
            if (tier == null) return DomainErrors.Club.TierUnknown(tierName);
            if (!tier.IsActive) return DomainErrors.Club.TierNotOnSale(tier.Name);
        }
        var duesFrequency = string.IsNullOrWhiteSpace(request.DuesFrequency) ? tier?.Cadence ?? "Monthly" : request.DuesFrequency.Trim();
        var rules = startDues || chargeFee ? await _rules.ReadAsync(organizationId, ct) : null;

        // What joining costs goes on an account kept in the workspace's currency, and a tier
        // priced in another (the workspace changed its currency after the tier was made)
        // can't be billed to it. Found out after the member and their fee were saved, the
        // refusal left both behind, for a retry to add again: so it is asked first.
        var feeToCharge = chargeFee && tier?.InitiationFee is > 0;
        var duesToStart = startDues && (request.DuesAmount ?? tier?.Price ?? 0) > 0;
        if (tier != null && (feeToCharge || duesToStart))
        {
            var currency = await _catalog.CurrencyAsync(organizationId, ct);
            if (!string.Equals(tier.Currency, currency, StringComparison.OrdinalIgnoreCase))
                return DomainErrors.Club.CurrencyMismatch(tier.Currency, currency);
        }

        var row = new ClubMember
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            OwnerUserId = userId,
            FirstName = first,
            LastName = last,
            Email = email,
            Phone = request.Phone?.Trim(),
            Tier = tier?.Name ?? (string.IsNullOrEmpty(tierName) ? "Bronze" : tierName),
            Status = string.IsNullOrWhiteSpace(request.Status) ? "Pending" : request.Status.Trim(),
            JoinedAtUtc = request.JoinedAtUtc ?? DateTime.UtcNow,
            RenewsAtUtc = request.RenewsAtUtc ?? DateTime.UtcNow.AddYears(1),
            DuesAmount = request.DuesAmount ?? tier?.Price ?? 0,
            DuesFrequency = duesFrequency,
            Notes = request.Notes,
            ContactId = request.ContactId,
            LeadId = request.LeadId,
            StartsOnUtc = request.StartsOnUtc,
            StartUndetermined = request.StartsOnUtc == null && request.StartUndetermined == true,
            PreferredLanguage = AppLanguages.Normalise(request.PreferredLanguage),
        };
        await _club.SaveMemberAsync(row, ct);
        // The house account opens with the member, and an opening balance is its first entry.
        var opened = await _ledger.OpenWithBalanceAsync(organizationId, row.Id, opening, ct);
        if (!opened.IsSuccess) return opened.Error;

        // What joining costs, when asked for: the tier's initiation fee, once (a retry finds
        // it posted), and the dues subscription, whose first period starts today.
        if (chargeFee && tier?.InitiationFee is { } fee && fee > 0)
        {
            var posted = await _ledger.PostChargeAsync(organizationId, new PostChargeRequest
            {
                MemberId = row.Id,
                Kind = "Dues",
                Description = $"Initiation fee, {tier.Name}",
                Amount = fee,
                VatRate = tier.VatRate,
                DueAtUtc = DateTime.UtcNow.AddDays(rules!.Billing.PaymentTermsDays).ToString("o"),
            }, $"initiation:{row.Id}", ct);
            if (!posted.IsSuccess) return posted.Error;
        }
        if (startDues && row.DuesAmount > 0)
        {
            var started = await _ledger.CreateSubscriptionAsync(organizationId, new SubscriptionWriteRequest
            {
                MemberId = row.Id,
                Name = $"{row.Tier} dues",
                Amount = row.DuesAmount,
                Cadence = Cadence(row.DuesFrequency),
                // Linked to the tier when it is one the catalogue keeps (not just one it would give).
                CatalogItemId = tier != null && tier.Id != Guid.Empty ? tier.Id : null,
            }, ct);
            if (!started.IsSuccess) return started.Error;
        }
        // The workspace's rules for a new member, once the member, the account and what joining
        // costs are all in place. Not for a row of an import: that member is not joining now.
        if (_automations != null && organizationId is Guid org && !request.IsImport)
            await _automations.DispatchAsync(AutomationCatalog.MemberCreated, new AutomationEvent(
                org, userId, row.Id.ToString(), $"{row.FirstName} {row.LastName}".Trim(), Email: row.Email, MemberId: row.Id), ct);
        return ToDto(row, opening);
    }

    /// <summary>A member's dues frequency as a subscription's cadence: Monthly unless it is one of the others.</summary>
    private static string Cadence(string frequency) =>
        frequency is "Quarterly" or "SemiAnnual" or "Annual" ? frequency : "Monthly";

    public async Task<Result<MemberDto>> UpdateMemberAsync(Guid id, Guid? organizationId, MemberWriteRequest request, CancellationToken ct = default)
    {
        var row = await _club.MemberAsync(id, organizationId, ct);
        if (row == null) return new Error("Member.NotFound", "That member was not found.");
        if (MemberTooLong(request) is { } tooLong) return tooLong;
        if (!AppLanguages.IsValidChoice(request.PreferredLanguage)) return LanguageInvalid;
        if (request.DuesAmount < 0 || request.HouseAccountBalance is < -MaxMoney or > MaxMoney || request.DuesAmount > MaxMoney)
            return MoneyInvalid;
        if (_user.UserId is { } editor && await LinksRefusedAsync(editor, organizationId, request, ct) is { } badLink) return badLink;
        var balance = (await _ledger.BalancesAsync(organizationId, null, ct)).GetValueOrDefault(row.Id);
        if (request.HouseAccountBalance is { } wanted && wanted != balance)
        {
            // A correction by hand is an entry on the ledger, for the difference, saying who
            // made it: no longer a figure typed over the balance that the next charge undid.
            if (await MayNotHandleMoneyAsync(organizationId, ct) is { } refused) return refused;
            var adjusted = await _ledger.AdjustBalanceAsync(organizationId, row.Id, wanted, null, ct);
            if (!adjusted.IsSuccess) return adjusted.Error;
            balance = adjusted.Value.Balance;
        }
        // A tier changed to one the club has, and offers: members keep a tier taken off sale,
        // but nobody is moved onto one.
        if (!string.IsNullOrWhiteSpace(request.Tier) && !string.Equals(request.Tier.Trim(), row.Tier, StringComparison.OrdinalIgnoreCase))
        {
            var tier = await _catalog.TierAsync(organizationId, request.Tier, ct);
            if (tier == null) return DomainErrors.Club.TierUnknown(request.Tier.Trim());
            if (!tier.IsActive) return DomainErrors.Club.TierNotOnSale(tier.Name);
            request.Tier = tier.Name;
        }
        if (!string.IsNullOrWhiteSpace(request.FirstName)) row.FirstName = request.FirstName.Trim();
        if (!string.IsNullOrWhiteSpace(request.LastName)) row.LastName = request.LastName.Trim();
        if (!string.IsNullOrWhiteSpace(request.Email)) row.Email = request.Email.Trim();
        // Sent as null, the phone or the notes are taken off; left out, they are kept.
        // Only "left out" used to be possible, so a member who asked for their number to
        // be deleted kept getting texts on it.
        if (request.Phone != null) row.Phone = request.Phone.Trim();
        else if (request.Clears(nameof(request.Phone))) row.Phone = null;
        if (!string.IsNullOrWhiteSpace(request.Tier)) row.Tier = request.Tier.Trim();
        if (!string.IsNullOrWhiteSpace(request.Status) && !string.Equals(request.Status.Trim(), row.Status, StringComparison.Ordinal))
        {
            row.Status = request.Status.Trim();
            // Set by a person, the status is theirs: the billing no longer reinstates a member
            // it lapsed once someone has decided otherwise.
            row.BillingLapsedAtUtc = null;
            row.StatusBeforeLapse = null;
        }
        if (request.JoinedAtUtc.HasValue) row.JoinedAtUtc = request.JoinedAtUtc.Value;
        if (request.RenewsAtUtc.HasValue) row.RenewsAtUtc = request.RenewsAtUtc.Value;
        if (request.DuesAmount.HasValue) row.DuesAmount = request.DuesAmount.Value;
        if (!string.IsNullOrWhiteSpace(request.DuesFrequency)) row.DuesFrequency = request.DuesFrequency.Trim();
        if (request.Notes != null) row.Notes = request.Notes;
        else if (request.Clears(nameof(request.Notes))) row.Notes = null;
        // Linked to the person in the sales records, or unlinked with an explicit null.
        if (request.ContactId != null) row.ContactId = request.ContactId;
        else if (request.Clears(nameof(request.ContactId))) row.ContactId = null;
        if (request.LeadId != null) row.LeadId = request.LeadId;
        else if (request.Clears(nameof(request.LeadId))) row.LeadId = null;
        // A date and "still to be decided" are one answer: either replaces the other.
        if (request.StartsOnUtc.HasValue)
        {
            row.StartsOnUtc = request.StartsOnUtc.Value;
            row.StartUndetermined = false;
        }
        else if (request.Clears(nameof(request.StartsOnUtc))) row.StartsOnUtc = null;
        if (request.StartUndetermined is bool undetermined && !request.StartsOnUtc.HasValue)
        {
            row.StartUndetermined = undetermined;
            if (undetermined) row.StartsOnUtc = null;
        }
        // The language the club writes in; an explicit null (or empty) clears it (English again).
        if (!string.IsNullOrWhiteSpace(request.PreferredLanguage)) row.PreferredLanguage = AppLanguages.Normalise(request.PreferredLanguage);
        else if (request.PreferredLanguage != null || request.Clears(nameof(request.PreferredLanguage))) row.PreferredLanguage = null;
        await _club.SaveMemberAsync(row, ct);
        return ToDto(row, balance);
    }

    /// <remarks>
    /// A member who still owes the club, is owed by it, has a tab open or a subscription
    /// running is not deleted: their charges and payments would stay on the books saying
    /// they were someone nobody can find, and a running subscription would go on billing.
    /// They are set Resigned or Lapsed instead, or settled first.
    /// </remarks>
    public async Task<Result> DeleteMemberAsync(Guid id, Guid? organizationId, CancellationToken ct = default)
    {
        if (await _club.MemberAsync(id, organizationId, ct) == null) return new Error("Member.NotFound", "That member was not found.");
        if (await _ledger.HasOpenAccountAsync(organizationId, id, ct)) return DomainErrors.Club.MemberHasOpenAccount;
        // A household's bills roll up to its primary: deleting them would leave the others with nobody to bill.
        if (await _club.PrimaryOfHouseholdAsync(id, organizationId, ct) is { } primary)
            return DomainErrors.Household.PrimaryOfHousehold(primary.Member, primary.Household);
        return await _club.DeleteMemberAsync(id, organizationId, ct)
            ? Result.Success()
            : new Error("Member.NotFound", "That member was not found.");
    }

    public async Task<Result> MergeMembersAsync(Guid keepId, Guid dropId, Guid? organizationId, CancellationToken ct = default) =>
        keepId != dropId && await _club.MergeMembersAsync(keepId, dropId, organizationId, ct)
            ? Result.Success()
            : new Error("Member.NotFound", "That member was not found.");

    public async Task<IReadOnlyList<VisitDto>> VisitsAsync(Guid? organizationId, CancellationToken ct = default)
    {
        var rows = await _club.VisitsAsync(organizationId, ct);
        return rows.Select(ToDto).ToList();
    }

    private static VisitDto ToDto(ClubVisit v) => new(v.Id, v.MemberId, v.MemberName, v.MemberTier, v.Venue, v.VisitedAtUtc, v.GuestCount, v.PointsAwarded, v.Notes);

    public async Task<IReadOnlyList<string>> VenuesAsync(Guid? organizationId, CancellationToken ct = default) =>
        (await _rules.ReadAsync(organizationId, ct)).Loyalty.VisitPointsByVenue.Keys.ToList();

    /// <remarks>
    /// The points a visit earns are the club's: the venue's points from the settings times
    /// the member's tier multiplier from the catalogue, saved with the visit as one entry
    /// on the loyalty ledger. The browser used to work them out from its own table, send the
    /// figure, and write the ledger entry in a second request that could fail on its own.
    /// </remarks>
    public async Task<Result<VisitDto>> CheckInAsync(Guid? organizationId, VisitWriteRequest request, CancellationToken ct = default)
    {
        var checkIn = await VisitAsync(organizationId, request, ct);
        if (checkIn.IsFailure) return checkIn.Error;
        await _club.AddVisitAsync(checkIn.Value.Visit, checkIn.Value.Earned, ct);
        return ToDto(checkIn.Value.Visit);
    }

    public async Task<Result<Foreseen>> ForeseeCheckInAsync(Guid? organizationId, VisitWriteRequest request, CancellationToken ct = default) =>
        (await VisitAsync(organizationId, request, ct)).Map(checkIn => new Foreseen(checkIn.Visit, null, checkIn.Visit.Venue) { Also = Points(checkIn.Visit) });

    private static IReadOnlyList<AlsoForeseen> Points(ClubVisit visit) => visit.PointsAwarded > 0 ? [new("points", visit.MemberName, visit.PointsAwarded)] : [];

    private async Task<Result<(ClubVisit Visit, LoyaltyLedgerEntry? Earned)>> VisitAsync(Guid? organizationId, VisitWriteRequest request, CancellationToken ct)
    {
        var member = await _club.MemberAsync(request.MemberId, organizationId, ct);
        if (member == null) return new Error("Member.NotFound", "That member was not found.");
        if (Longer(request.Venue, 32)) return TooLong("A venue", 32);
        var rules = await _rules.ReadAsync(organizationId, ct);
        var asked = string.IsNullOrWhiteSpace(request.Venue) ? "Lounge" : request.Venue.Trim();
        // As the settings write it: "spa" would be counted apart from "Spa".
        var venue = rules.Loyalty.VisitPointsByVenue.Keys.FirstOrDefault(v => string.Equals(v, asked, StringComparison.OrdinalIgnoreCase)) ?? asked;
        var name = $"{member.FirstName} {member.LastName}".Trim();
        var points = request.AwardPoints == false ? 0 : rules.PointsForVisit(venue, member.Tier);
        var now = DateTime.UtcNow;
        var visit = new ClubVisit
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            MemberId = member.Id,
            MemberName = name,
            MemberTier = member.Tier,
            Venue = venue,
            VisitedAtUtc = now,
            GuestCount = Math.Max(0, request.GuestCount),
            PointsAwarded = points,
            Notes = request.Notes,
        };
        var earned = points <= 0 ? null : new LoyaltyLedgerEntry
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            MemberId = member.Id,
            MemberName = name,
            Kind = "Earned",
            Reason = "Visit",
            Points = points,
            Note = $"{venue} check-in",
            CreatedAtUtc = now,
        };
        return (visit, earned);
    }

    private static readonly Error VisitNotFound = new("Visit.NotFound", "That visit was not found.");

    public async Task<Result> DeleteVisitAsync(Guid id, Guid? organizationId, CancellationToken ct = default) =>
        await _club.DeleteVisitAsync(id, organizationId, ct) ? Result.Success() : VisitNotFound;

    public async Task<Result<VisitDto>> TakeBackCheckInAsync(Guid id, Guid? organizationId, CancellationToken ct = default)
    {
        var visit = await RecentVisitAsync(id, organizationId, ct);
        if (visit.IsSuccess) await _club.TakeBackVisitAsync(visit.Value, ct);
        return visit.Map(ToDto);
    }

    public async Task<Result<Foreseen>> ForeseeTakeBackAsync(Guid id, Guid? organizationId, CancellationToken ct = default) =>
        (await RecentVisitAsync(id, organizationId, ct)).Map(visit => new Foreseen(visit, visit.Venue, null) { Also = [new("visit", visit.MemberName, At: visit.VisitedAtUtc), .. Points(visit)] });

    private async Task<Result<ClubVisit>> RecentVisitAsync(Guid id, Guid? organizationId, CancellationToken ct)
    {
        var visit = await _club.VisitAsync(id, organizationId, ct);
        if (visit == null) return VisitNotFound;
        return visit.VisitedAtUtc >= DateTime.UtcNow.AddDays(-1) ? visit : new Error("Visit.Conflict", "Only a check-in of the last 24 hours can be taken back. An older visit is deleted on the Visits page.");
    }

    public async Task<IReadOnlyList<LoyaltyEntryDto>> LedgerAsync(Guid? organizationId, CancellationToken ct = default)
    {
        var rows = await _club.LedgerAsync(organizationId, ct);
        return rows.Select(e => new LoyaltyEntryDto(e.Id, e.MemberId, e.MemberName, e.Kind, e.Reason, e.Points, e.Note, e.CreatedAtUtc)).ToList();
    }

    public async Task<Result<LoyaltyEntryDto>> AddLedgerAsync(Guid? organizationId, LoyaltyWriteRequest request, CancellationToken ct = default)
    {
        // Points go to a member of this workspace. A name alone used to be enough, which
        // let an entry point at any id at all.
        var member = await _club.MemberAsync(request.MemberId, organizationId, ct);
        if (member == null) return new Error("Member.NotFound", "That member was not found.");
        var name = $"{member.FirstName} {member.LastName}".Trim();
        if (Longer(request.Kind, 32)) return TooLong("A kind", 32);
        if (Longer(request.Reason, 40)) return TooLong("A reason", 40);
        var entry = new LoyaltyLedgerEntry
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            MemberId = request.MemberId,
            MemberName = name,
            Kind = string.IsNullOrWhiteSpace(request.Kind) ? "Earned" : request.Kind.Trim(),
            Reason = string.IsNullOrWhiteSpace(request.Reason) ? "ManualAdjustment" : request.Reason.Trim(),
            Points = request.Points,
            Note = request.Note,
            CreatedAtUtc = DateTime.UtcNow,
        };
        await _club.AddLedgerAsync(entry, ct);
        return new LoyaltyEntryDto(entry.Id, entry.MemberId, entry.MemberName, entry.Kind, entry.Reason, entry.Points, entry.Note, entry.CreatedAtUtc);
    }

    public async Task<Result> DeleteLedgerAsync(Guid id, Guid? organizationId, CancellationToken ct = default) =>
        await _club.DeleteLedgerAsync(id, organizationId, ct) ? Result.Success() : new Error("Loyalty.NotFound", "That entry was not found.");

    private const decimal MaxMoney = 1_000_000_000m;
    private static readonly Error MoneyInvalid = new("Member.MoneyInvalid", "Dues can't be negative, and amounts must be under 1,000,000,000.");
    private static readonly Error LanguageInvalid = new("Member.LanguageInvalid", "The language is English (en), German (de) or French (fr), or none to follow the workspace.");

    private static bool Longer(string? value, int max) => (value?.Trim().Length ?? 0) > max;

    private static Error TooLong(string what, int max) => new("Club.TooLong", $"{what} can be at most {max} characters.");

    /// <summary>The column widths, checked here so a long value is a sentence, not a 500.</summary>
    private static Error? MemberTooLong(MemberWriteRequest r) =>
        Longer(r.FirstName, 100) ? TooLong("A first name", 100)
        : Longer(r.LastName, 100) ? TooLong("A last name", 100)
        : Longer(r.Email, 256) ? TooLong("An email", 256)
        : Longer(r.Phone, 64) ? TooLong("A phone number", 64)
        : Longer(r.Tier, 32) ? TooLong("A tier", 32)
        : Longer(r.Status, 32) ? TooLong("A status", 32)
        : Longer(r.DuesFrequency, 32) ? TooLong("A dues frequency", 32)
        : null;

    /// <summary>
    /// A balance set when the member is added or changed is money, so it takes the money
    /// permission on top of managing members. Null when the caller holds it.
    /// </summary>
    private async Task<Error?> MayNotHandleMoneyAsync(Guid? organizationId, CancellationToken ct)
    {
        if (_user.UserId is not { } userId) return DomainErrors.Permission.Missing(Domain.Common.MemberPermissions.ManageMoney);
        var held = await _permissions.PermissionsAsync(userId, organizationId, ct);
        return held.Contains(Domain.Common.MemberPermissions.ManageMoney)
            ? null
            : DomainErrors.Permission.Missing(Domain.Common.MemberPermissions.ManageMoney, "set a member's house balance");
    }

    private static MemberDto ToDto(ClubMember m, decimal balance) => new(
        m.Id, m.FirstName, m.LastName, m.Email, m.Phone, m.Tier, m.Status,
        m.JoinedAtUtc, m.RenewsAtUtc, m.DuesAmount, m.DuesFrequency, balance, m.Notes, m.BillingLapsedAtUtc, m.ContactId, m.LeadId,
        m.StartsOnUtc, m.StartUndetermined, m.DealId, m.PreferredLanguage);
}
