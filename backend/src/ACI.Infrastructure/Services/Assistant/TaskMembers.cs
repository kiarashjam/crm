using ACI.Application.Common;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>
/// Which member a task is about. A task has no member of its own: the ones that CadenceE makes for a member at risk have the
/// name in the title, and of the others ("Invite them for a coffee") only the rule or the list that made them knows.
/// </summary>
internal static class TaskMembers
{
    /// <summary>The tasks that were made for this member.</summary>
    public static async Task<List<Guid>> MadeForAsync(AppDbContext db, Guid memberId, Guid organizationId, CancellationToken ct)
    {
        var made = await db.ClubMemberRisks.AsNoTracking().Where(r => r.OrganizationId == organizationId && r.MemberId == memberId && r.SaveTaskId != null).Select(r => r.SaveTaskId!.Value).ToListAsync(ct);
        made.AddRange(await db.AutomationRuns.AsNoTracking().Where(r => r.OrganizationId == organizationId && r.MemberId == memberId)
            .Join(db.AutomationRunSteps.Where(s => s.TaskId != null), r => r.Id, s => s.RunId, (_, s) => s.TaskId!.Value).ToListAsync(ct));
        return made;
    }

    /// <summary>For whom each of these tasks was made, as far as somebody knows it. A member whose data is erased has no name any more.</summary>
    public static async Task<IReadOnlyDictionary<Guid, (Guid Id, string Name)>> OfAsync(AppDbContext db, IEnumerable<Guid> tasks, Guid organizationId, CancellationToken ct)
    {
        var ids = tasks.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, (Guid, string)>();
        var made = await db.ClubMemberRisks.AsNoTracking().Where(r => r.OrganizationId == organizationId && r.SaveTaskId != null && ids.Contains(r.SaveTaskId.Value))
            .Select(r => new { Task = r.SaveTaskId!.Value, Member = r.MemberId }).ToListAsync(ct);
        made.AddRange(await db.AutomationRuns.AsNoTracking().Where(r => r.OrganizationId == organizationId && r.MemberId != null)
            .Join(db.AutomationRunSteps.Where(s => s.TaskId != null && ids.Contains(s.TaskId.Value)), r => r.Id, s => s.RunId, (r, s) => new { Task = s.TaskId!.Value, Member = r.MemberId!.Value }).ToListAsync(ct));
        var members = made.Select(m => m.Member).Distinct().ToList();
        var names = await db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId && m.ErasedAtUtc == null && members.Contains(m.Id))
            .Select(m => new { m.Id, m.FirstName, m.LastName }).ToDictionaryAsync(m => m.Id, m => LookText.Join(" ", m.FirstName, m.LastName), ct);
        return made.Where(m => names.GetValueOrDefault(m.Member) != null).DistinctBy(m => m.Task).ToDictionary(m => m.Task, m => (m.Member, names[m.Member]!));
    }
}
