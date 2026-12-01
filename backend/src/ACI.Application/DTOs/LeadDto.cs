namespace ACI.Application.DTOs;

public record LeadDto(
    Guid Id,
    string Name,
    string Email,
    string? Phone,
    Guid? CompanyId,
    string? CompanyName,
    string? Source,
    string Status,
    Guid? LeadSourceId,
    Guid? LeadStatusId,
    int? LeadScore,
    DateTime? LastContactedAt,
    string? Description,
    string? LifecycleStage,
    bool IsConverted,
    DateTime? ConvertedAtUtc,
    DateTime CreatedAtUtc,
    Guid? AssignedToUserId = null,
    string? AssignedToName = null,
    string? PipelineState = null,
    string? JobTitle = null,
    string? Country = null,
    string? Industry = null,
    string? CompanySize = null,
    DateTime? FirstResponseAtUtc = null,
    DateTime? FirstResponseDueAtUtc = null,
    bool SlaBreached = false,
    Guid? QueueId = null,
    string? QueueName = null,
    Guid? TerritoryId = null,
    string? TerritoryName = null,
    int EmailOpenCount = 0,
    string? EnrichedDomain = null,
    bool ScoreIsManual = false,
    Guid? ReferredByContactId = null,
    string? ReferredByContactName = null,
    IReadOnlyList<ContactRelationshipDto>? Relationships = null,
    // The lead as of this read. An edit that sends it back is refused once anyone has
    // saved the lead since (see UpdateLeadRequest.Version).
    Guid? Version = null,
    // A person or an establishment (LeadKinds), with what an establishment has.
    string Kind = "person",
    string? EstablishmentType = null,
    string? AddressLine = null,
    string? PostalCode = null,
    string? City = null,
    string? Website = null,
    int? Seats = null,
    string? ContactPersonName = null,
    string? ContactPersonRole = null,
    string? ContactPersonEmail = null,
    string? ContactPersonPhone = null,
    // What the conversion made of it, so its page can lead there: there was no way from a
    // converted lead to its deal.
    Guid? ConvertedToContactId = null,
    Guid? ConvertedToDealId = null,
    Guid? ConvertedToCompanyId = null,
    // The language set on the lead ("fr", "en", "de"); null follows the workspace's.
    string? Language = null);

/// <summary>The lead to fold into the one named in the route.</summary>
public record MergeLeadsRequest(Guid OtherLeadId);
