using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantWorkReads
{
    private const string NoIndustry = "No industry";

    public async Task<Result<AssistantWorkList<AssistantCompanyRow>>> CompaniesAsync(Guid userId, Guid organizationId, AssistantCompanyQuery query, CancellationToken ct = default)
    {
        var asked = new Asked(query);
        var here = await PlaceAsync(organizationId, ct);
        var sales = await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct);
        var groupBy = asked.Word("group", query.GroupBy, "town", "industry");
        var withDeals = asked.Word("deals", query.Deals, "open", "won", "none");
        if (withDeals != null && !sales) return DomainErrors.Modules.Off(WorkspaceModules.Sales);

        var all = (await _db.Companies.AsNoTracking().Where(c => c.OrganizationId == organizationId).Select(c => new { c.Id, c.Name, c.Location, c.Industry }).ToListAsync(ct))
            .Select(c => (c.Id, c.Name, Town: Blank(c.Location), Industry: Blank(c.Industry))).ToList();
        var towns = asked.PickTown(query.Town, all.Select(c => c.Town), "company");
        var industries = asked.PickTyped("industry", query.Industry, all.Select(c => c.Industry ?? NoIndustry).Distinct().Order(StringComparer.Ordinal).ToList(), NoIndustry, "No company has an industry written down.");
        var ids = asked.Ids(query.Ids);
        if (asked.Refusal is { } refusal) return refusal;

        var deals = withDeals == null ? null : await CompanyDeals.OfAsync(_db, null, userId, organizationId, ct);
        var found = all.Where(c => ids?.Contains(c.Id) != false
            && towns?.Contains(MatchKeys.Fold(c.Town ?? NoTown)) != false
            && industries?.Contains(MatchKeys.Fold(c.Industry ?? NoIndustry)) != false
            && (withDeals switch { "open" => deals!(c.Id).Open.Count > 0, "won" => deals!(c.Id).Won.Count > 0, "none" => deals!(c.Id) is { Open.Count: 0, Won.Count: 0 }, _ => true })
            && asked.Words.AreIn(c.Name, c.Town, c.Industry)).ToList();
        var answer = new AssistantWorkList<AssistantCompanyRow>(found.Count, asked.Page, null)
        {
            Note = LookText.Join(" ", asked.Note, asked.Words.Left(found.Count)), AllHave = AllHave(found, ("town", c => c.Town), ("industry", c => c.Industry)),
        };
        if (groupBy != null)
        {
            var (groups, more) = Grouped(asked, found, c => (null, groupBy == "town" ? c.Town ?? NoTown : c.Industry ?? NoIndustry));
            answer = answer with { Groups = groups, MoreGroups = more };
        }
        if (groupBy != null && query.Take == null || asked.Take == 0) return answer;

        var page = PageOf(asked, found.OrderBy(c => MatchKeys.Fold(c.Name), StringComparer.Ordinal).ThenBy(c => c.Id));
        var listed = page.Select(c => c.Id).ToList();
        deals ??= sales ? await CompanyDeals.OfAsync(_db, listed, userId, organizationId, ct) : null;
        var talks = await LastTalks.OfCompaniesAsync(_db, listed, userId, organizationId, here.Zone, ct);
        var people = (await _db.Contacts.AsNoTracking().Where(c => c.OrganizationId == organizationId && !c.IsArchived && c.CompanyId != null && listed.Contains(c.CompanyId.Value))
            .Select(c => new { c.Id, Company = c.CompanyId!.Value, c.Name, c.JobTitle, c.Phone, c.Email }).ToListAsync(ct)).ToLookup(c => c.Company);
        var with = people.SelectMany(c => c).Select(c => c.Id).ToList();
        var spoken = await LastTalks.OfContactsAsync(_db, with, userId, organizationId, here.Zone, ct);
        var stopped = await DoNotContactRules.ContactsAsync(_db, organizationId, with, ct);
        return answer with
        {
            Items = page.Select(c =>
            {
                // The app marks nobody as the one to call, so it is whom the team knows best: the one it last had to do with.
                var contact = people[c.Id].OrderByDescending(p => spoken[p.Id].At ?? spoken[p.Id].Note?.At).ThenBy(p => p.Name, StringComparer.Ordinal).FirstOrDefault();
                var of = deals?.Invoke(c.Id);
                return new AssistantCompanyRow(c.Id, c.Name, c.Industry, c.Town,
                    contact == null ? null : new(contact.Id, contact.Name, Blank(contact.JobTitle), Blank(contact.Phone), Blank(contact.Email), stopped.Contains(contact.Id)), people[c.Id].Count(),
                    of?.Open.Count > 0 ? of.Open : null, of?.Won.Count > 0 ? of.Won : null, talks[c.Id].In(here.Zone));
            }).ToList(),
        };
    }
}
