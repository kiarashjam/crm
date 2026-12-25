using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;

namespace ACI.Infrastructure.Persistence;

/// <summary>
/// Which deals someone can see: in an organization, its deals less the private ones
/// that are neither theirs nor theirs to manage; with none, their own.
/// </summary>
/// <remarks>
/// Every query that reads deals goes through this, not only the deal list. Private
/// deals were hidden from the list and the detail page while reports, company totals,
/// line items, attachments and custom fields still read them.
/// </remarks>
public static class DealVisibility
{
    public static IQueryable<Deal> VisibleTo(this IQueryable<Deal> deals, AppDbContext db, Guid userId, Guid? organizationId) =>
        organizationId == null
            ? deals.Where(d => d.UserId == userId && d.OrganizationId == null)
            : deals.Where(d => d.OrganizationId == organizationId
                && (!d.IsPrivate
                    || d.UserId == userId
                    || d.AssigneeId == userId
                    || db.OrganizationMembers.Where(m => m.OrganizationId == organizationId && m.UserId == userId).Any(SeesAllDeals)));

    /// <summary>
    /// The workspace's activities, less those on a private deal the caller cannot see.
    /// They carry the deal's name and what was said on the call, and Recent Activity and
    /// the Reports chart read them from here, so they are as hidden as the deal is.
    /// </summary>
    public static IQueryable<Activity> VisibleTo(this IQueryable<Activity> activities, AppDbContext db, Guid userId, Guid? organizationId)
    {
        var visibleDeals = db.Deals.VisibleTo(db, userId, organizationId);
        var inWorkspace = organizationId == null
            ? activities.Where(a => a.UserId == userId && a.OrganizationId == null)
            : activities.Where(a => a.OrganizationId == organizationId);
        return inWorkspace.Where(a => a.DealId == null || visibleDeals.Any(d => d.Id == a.DealId));
    }

    /// <summary>
    /// The workspace's tasks, less those on a private deal the caller cannot see. Such
    /// a task shows the deal's name, and its title and notes are about the deal, so it
    /// is as hidden as the deal is.
    /// </summary>
    public static IQueryable<TaskItem> VisibleTo(this IQueryable<TaskItem> tasks, AppDbContext db, Guid userId, Guid? organizationId)
    {
        var visibleDeals = db.Deals.VisibleTo(db, userId, organizationId);
        var inWorkspace = organizationId == null
            ? tasks.Where(t => t.UserId == userId && t.OrganizationId == null)
            : tasks.Where(t => t.OrganizationId == organizationId);
        return inWorkspace.Where(t => t.DealId == null || visibleDeals.Any(d => d.Id == t.DealId));
    }

    // Who may see every deal, in SQL: MemberPermissions.Effective holding SeeAllDeals.
    // The owner always; a member with a list of their own when it holds it; one with a
    // preset when the preset does; and a member from before presets when they were a manager.
    private static readonly string[] PresetsSeeingAll = MemberPermissions.PresetsWith(MemberPermissions.SeeAllDeals);
    private static readonly string SeeAllStored = MemberPermissions.Stored(MemberPermissions.SeeAllDeals);

    /// <summary>Whether a membership sees every deal of its organization, private ones too.</summary>
    public static readonly System.Linq.Expressions.Expression<Func<OrganizationMember, bool>> SeesAllDeals = m =>
        m.Role == OrgMemberRole.Owner
        || (m.Permissions != null
            ? m.Permissions.Contains(SeeAllStored)
            : m.PermissionPreset != null
                ? PresetsSeeingAll.Contains(m.PermissionPreset)
                : m.Role == OrgMemberRole.Manager);
}
