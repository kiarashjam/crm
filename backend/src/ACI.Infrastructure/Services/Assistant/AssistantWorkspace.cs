using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantWorkspace"/>
public sealed class AssistantWorkspace : IAssistantWorkspace
{
    private readonly AppDbContext _db;
    private readonly IWorkspaceModules _modules;
    private readonly ILeadStatusRepository _statuses;
    private readonly ILeadSourceRepository _sources;

    public AssistantWorkspace(AppDbContext db, IWorkspaceModules modules, ILeadStatusRepository statuses, ILeadSourceRepository sources)
    {
        _db = db;
        _modules = modules;
        _statuses = statuses;
        _sources = sources;
    }

    public async Task<IReadOnlyList<LookPersonDto>> PeopleAsync(Guid organizationId, CancellationToken ct = default)
    {
        var teams = (await (
            from m in _db.SalesTeamMembers.AsNoTracking()
            join t in _db.SalesTeams.AsNoTracking() on m.TeamId equals t.Id
            where t.OrganizationId == organizationId
            orderby t.Name
            select new { m.UserId, t.Name }).ToListAsync(ct)).ToLookup(t => t.UserId, t => t.Name);
        var members = await _db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId)
            .Select(m => new { Membership = m, m.User.Name, m.User.Email }).ToListAsync(ct);
        var named = members.ToLookup(m => MatchKeys.Fold(m.Name));
        return members.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Membership.UserId)
            .Select(m => Person(m.Membership, m.Name, LookText.Join(", ", teams[m.Membership.UserId].ToArray()), named[MatchKeys.Fold(m.Name)].Count() > 1 ? m.Email : null))
            .ToList();
    }

    private static LookPersonDto Person(OrganizationMember member, string name, string? team, string? email)
    {
        var (preset, may) = (MemberPermissions.PresetOf(member.Role, member.PermissionPreset), MemberAccess.PermissionsOf(member));
        // What a role is for says nothing of somebody whose permissions the owner changed.
        var (role, does) = !MemberPermissions.IsCustomised(member.Role, member.PermissionPreset, member.Permissions) ? (preset.Label, preset.Description)
            : ($"{preset.Label}, changed", may.Count == 0 ? "Reads, and changes nothing." : $"May {string.Join(", ", MemberPermissions.All.Where(p => may.Contains(p.Key)).Select(p => MemberPermissions.Phrase(p.Key)))}.");
        return new(member.UserId, name, team, may.Contains(MemberPermissions.EditRecords), role, does, may.Contains(MemberPermissions.FrontDesk), may.Contains(MemberPermissions.ClubMembers),
            may.Contains(MemberPermissions.DeleteRecords), may.Contains(MemberPermissions.SeeAllDeals), email);
    }

    public async Task<LookChoicesDto> ChoicesAsync(Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var sales = await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct);
        var club = await _modules.IsOnAsync(organizationId, WorkspaceModules.Club, ct);
        var leads = _db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId);
        var own = await _db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.Currency).FirstOrDefaultAsync(ct);
        var ofDeals = !sales ? [] : await _db.Deals.AsNoTracking().VisibleTo(_db, userId, organizationId).Select(d => d.Currency).Distinct().ToListAsync(ct);
        return new LookChoicesDto(
            !sales ? null : InUseToo((await _statuses.GetByOrganizationIdAsync(organizationId, ct)).Select(s => s.Name), await leads.Select(l => l.Status).Distinct().ToListAsync(ct)),
            !sales ? null : InUseToo((await _sources.GetByOrganizationIdAsync(organizationId, ct)).Select(s => s.Name), await leads.Select(l => l.Source).Distinct().ToListAsync(ct)),
            !sales ? null : [.. LeadTracker.DropoutReasons.Select(r => new LookLossReasonDto(r.Id, r.Name, "theirs")),
                .. LeadTracker.RejectionReasons.Select(r => new LookLossReasonDto(r.Id, r.Name, "ours"))],
            !sales ? null : DealLossReasons,
            !sales ? null : LeadTracker.Steps,
            !sales ? null : await PipelinesAsync(organizationId, ct),
            await _db.Tags.AsNoTracking().Where(t => t.OrganizationId == organizationId).Select(t => t.Name).OrderBy(n => n).ToListAsync(ct),
            !club ? null : await TiersAsync(organizationId, ct),
            InUseToo([own ?? RegionalSettings.DefaultCurrency], ofDeals),
            !club ? null : await SpacesAsync(organizationId, ct));
    }

    public async Task<TimeZoneInfo> ZoneAsync(Guid organizationId, CancellationToken ct = default) =>
        RegionalSettings.ZoneOf(await _db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.TimeZone).FirstOrDefaultAsync(ct));

    /// <summary>The list, then what records hold besides: older leads keep a word that was since taken off it.</summary>
    private static List<string> InUseToo(IEnumerable<string> listed, IEnumerable<string?> used) =>
        listed.Concat(used.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!.Trim()).Order()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>What Deal.ClosedReasonCategory may say.</summary>
    private static readonly IReadOnlyList<NamedChoice> DealLossReasons =
    [
        new("Price", "Price"), new("Timing", "Timing"), new("Competitor", "Competitor"), new("NoDecision", "No decision"),
        new("FeatureGap", "Something they need is missing"), new("ChampionLeft", "The person who wanted it left"), new("Other", "Other"),
    ];

    private async Task<IReadOnlyList<LookPipelineDto>> PipelinesAsync(Guid organizationId, CancellationToken ct)
    {
        var pipelines = await _db.Pipelines.AsNoTracking().Where(p => p.OrganizationId == organizationId)
            .OrderBy(p => p.DisplayOrder).ThenBy(p => p.Name)
            .Select(p => new { p.Id, p.Name, Stages = p.DealStages.OrderBy(s => s.DisplayOrder).ThenBy(s => s.Name).Select(s => new LookStageDto(s.Id, s.Name, s.IsWon, s.IsLost)).ToList() })
            .ToListAsync(ct);
        // Without a pipeline of its own the board shows these, and a deal names its stage.
        return pipelines.Count == 0
            ? [new LookPipelineDto(null, null, DealBoardService.DefaultStages.Select(s => new LookStageDto(null, s, s == "Closed Won", s == "Closed Lost")).ToList())]
            : pipelines.Select(p => new LookPipelineDto(p.Id, p.Name, p.Stages)).ToList();
    }

    /// <summary>Read here and not through the catalog, which writes the usual tiers when a club has none yet.</summary>
    private async Task<IReadOnlyList<string>> TiersAsync(Guid organizationId, CancellationToken ct)
    {
        var tiers = await _db.ClubCatalogItems.AsNoTracking()
            .Where(i => i.OrganizationId == organizationId && i.Kind == CatalogKinds.Membership && i.IsActive)
            .OrderBy(i => i.SortOrder).ThenBy(i => i.Name).Select(i => i.Name).ToListAsync(ct);
        return tiers.Count > 0 ? tiers : ClubCatalogService.DefaultTiers.Select(t => t.Name).ToList();
    }

    private async Task<IReadOnlyList<LookSpaceDto>> SpacesAsync(Guid organizationId, CancellationToken ct) =>
        (await _db.ClubResources.AsNoTracking().Where(r => r.OrganizationId == organizationId && r.Active)
            .OrderBy(r => r.SortOrder).ThenBy(r => r.Name)
            .Select(r => new { r.Id, r.Name, r.Capacity, r.DepositAmount, r.Currency }).ToListAsync(ct))
        .Select(r => new LookSpaceDto(r.Id, r.Name, r.Capacity, r.DepositAmount > 0 ? LookText.Money(r.DepositAmount, r.Currency) : null)).ToList();
}
