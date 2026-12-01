using ACI.Domain.Entities;

namespace ACI.Application.Interfaces;

public interface ILeadOpsRepository
{
    /// <summary>An open lead with this email in the workspace: the organization's, or with none, the user's own.</summary>
    Task<Lead?> FindOpenByEmailAsync(Guid userId, Guid? organizationId, string email, Guid? exceptId, CancellationToken ct = default);

    /// <summary>
    /// Who the workspace already has with this email, not as an open lead: its club member (the
    /// latest, whatever their status, not erased), and its latest converted lead. Either may be null.
    /// </summary>
    Task<(Lead? ConvertedLead, ClubMember? Member)> FindKnownByEmailAsync(Guid organizationId, string email, CancellationToken ct = default);

    /// <summary>An open establishment lead with this name in this city, in the workspace.</summary>
    Task<Lead?> FindOpenEstablishmentAsync(Guid userId, Guid? organizationId, string name, string city, Guid? exceptId, CancellationToken ct = default);
    /// <summary>A company with this domain in the workspace: the organization's, or with none, the user's own.</summary>
    Task<Company?> FindCompanyByDomainAsync(Guid userId, Guid? organizationId, string domain, CancellationToken ct = default);
    Task<IReadOnlyList<LeadScoringRule>> GetScoringRulesAsync(Guid? organizationId, CancellationToken ct = default);
    Task ReplaceScoringRulesAsync(Guid? organizationId, IReadOnlyList<LeadScoringRule> rules, CancellationToken ct = default);
    Task<IReadOnlyList<LeadAssignmentRule>> GetAssignmentRulesAsync(Guid? organizationId, CancellationToken ct = default);
    Task SaveAssignmentRuleAsync(LeadAssignmentRule rule, CancellationToken ct = default);
    Task DeleteAssignmentRuleAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<LeadTerritory>> GetTerritoriesAsync(Guid? organizationId, CancellationToken ct = default);
    Task SaveTerritoryAsync(LeadTerritory territory, CancellationToken ct = default);
    Task DeleteTerritoryAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<LeadQueue>> GetQueuesAsync(Guid? organizationId, CancellationToken ct = default);
    Task SaveQueueAsync(LeadQueue queue, CancellationToken ct = default);
    Task DeleteQueueAsync(Guid id, Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> MemberUserIdsAsync(Guid? organizationId, CancellationToken ct = default);
    Task<int> GetSlaHoursAsync(Guid? organizationId, CancellationToken ct = default);
    Task SetSlaHoursAsync(Guid? organizationId, int hours, CancellationToken ct = default);
    Task AddStatusEventAsync(LeadStatusEvent statusEvent, CancellationToken ct = default);
    Task<IReadOnlyList<LeadStatusEvent>> GetStatusEventsAsync(Guid leadId, CancellationToken ct = default);
    Task<IReadOnlyList<LeadCaptureForm>> GetFormsAsync(Guid? organizationId, CancellationToken ct = default);
    Task<LeadCaptureForm?> GetFormByTokenAsync(string token, CancellationToken ct = default);
    Task SaveFormAsync(LeadCaptureForm form, CancellationToken ct = default);
    Task<IReadOnlyList<Lead>> LeadsForReportAsync(Guid? organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<Lead>> OverdueFirstResponseAsync(DateTime utcNow, int take, CancellationToken ct = default);
    /// <summary>
    /// Saves a lead read through this repository. Throws ConcurrencyConflictException,
    /// and lets go of the copy, when someone saved the lead after it was read, so a
    /// caller that tries again reads the newer one.
    /// </summary>
    Task SaveLeadAsync(Lead lead, CancellationToken ct = default);
    Task<Lead?> GetLeadAsync(Guid id, CancellationToken ct = default);
    Task<int> IncrementEmailOpensAsync(Guid leadId, CancellationToken ct = default);
    Task<int> RescoreOpenLeadsAsync(DateTime utcNow, CancellationToken ct = default);
}
