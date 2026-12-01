namespace ACI.Domain.Entities;

/// <summary>
/// Lead (prospect) owned by a user; optional company link. Status: New, Contacted, Qualified, Lost.
/// </summary>
public class Lead : Common.BaseEntity, Common.IVersioned
{
    public Guid UserId { get; set; }
    public Guid? OrganizationId { get; set; }
    /// <summary>User this lead is assigned to (its owner within the org). Null = unassigned.</summary>
    public Guid? AssignedToUserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }

    /// <summary>
    /// The language Cadence writes to this person in ("fr", "en", "de"): the welcome, the
    /// meeting invitation and, once they are a member, the club's emails. Null: the
    /// workspace's own (see AppLanguages.ForLead), so nobody has to be set one by one.
    /// </summary>
    public string? Language { get; set; }
    public Guid? CompanyId { get; set; }
    /// <summary>The contact who referred this lead. Null when nobody did, or nobody was recorded.</summary>
    public Guid? ReferredByContactId { get; set; }
    /// <summary>Source: website, referral, ads, events, manual (legacy string).</summary>
    public string? Source { get; set; }
    /// <summary>Status: New, Contacted, Qualified, Lost (legacy string).</summary>
    public string Status { get; set; } = "New";
    public Guid? LeadSourceId { get; set; }
    public Guid? LeadStatusId { get; set; }
    public int? LeadScore { get; set; }
    public DateTime? LastContactedAt { get; set; }
    public string? Description { get; set; }
    public string? LifecycleStage { get; set; }
    /// <summary>
    /// Serialized JSON of the lead's structured sales-lifecycle progression
    /// (outreach → meeting → contract → signature → deposit). The frontend owns
    /// the shape; the backend just persists it so the whole org shares one view.
    /// </summary>
    public string? PipelineState { get; set; }
    public string? JobTitle { get; set; }
    public string? Country { get; set; }
    public string? Industry { get; set; }
    public string? CompanySize { get; set; }

    /// <summary>
    /// Who the lead is: a person (<see cref="LeadKinds.Person"/>), or a business such as a
    /// restaurant (<see cref="LeadKinds.Establishment"/>). For an establishment,
    /// <see cref="Name"/> is the business's name, <see cref="Email"/> and <see cref="Phone"/>
    /// its own (the email may be empty), and the person to speak to is the contact person.
    /// </summary>
    public string Kind { get; set; } = LeadKinds.Person;

    /// <summary>What kind of establishment: one of <see cref="LeadKinds.EstablishmentTypes"/>.</summary>
    public string? EstablishmentType { get; set; }
    public string? AddressLine { get; set; }
    public string? PostalCode { get; set; }
    public string? City { get; set; }
    public string? Website { get; set; }
    /// <summary>How many guests it seats, for a restaurant, café or bar.</summary>
    public int? Seats { get; set; }

    /// <summary>The person to speak to at an establishment.</summary>
    public string? ContactPersonName { get; set; }
    public string? ContactPersonRole { get; set; }
    public string? ContactPersonEmail { get; set; }
    public string? ContactPersonPhone { get; set; }
    /// <summary>True when a person typed the score. Automatic rules leave it alone.</summary>
    public bool ScoreIsManual { get; set; }
    public DateTime? FirstResponseAtUtc { get; set; }
    public DateTime? FirstResponseDueAtUtc { get; set; }
    public bool SlaBreached { get; set; }
    public DateTime? SlaNotifiedAtUtc { get; set; }
    public Guid? QueueId { get; set; }
    public Guid? TerritoryId { get; set; }
    public int EmailOpenCount { get; set; }
    /// <summary>Domain taken from the email when the company was filled in automatically.</summary>
    public string? EnrichedDomain { get; set; }
    public bool IsConverted { get; set; }
    public DateTime? ConvertedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }

    // Conversion traceability - what entities were created from this lead
    public Guid? ConvertedToContactId { get; set; }
    public Guid? ConvertedToDealId { get; set; }
    public Guid? ConvertedToCompanyId { get; set; }

    /// <summary>
    /// When someone deleted the contact this lead was given. Every lead with a name and
    /// an email gets a person contact automatically; once a person deleted that contact,
    /// none is made for the lead again, or the delete would be undone the next time
    /// anyone saved the lead. Converting the lead into a contact clears it, and so does
    /// linking the lead to a contact someone added again under its email.
    /// </summary>
    public DateTime? PersonContactRemovedAtUtc { get; set; }

    /// <summary>The import that created this lead (see <see cref="ImportBatch"/>); null for one made any other way.</summary>
    public Guid? ImportBatchId { get; set; }

    /// <summary>A new value on every save; an edit made from an older one is refused (see <see cref="Deal.Version"/>).</summary>
    public Guid Version { get; set; }

    public User User { get; set; } = null!;
    public User? UpdatedByUser { get; set; }
    public User? AssignedToUser { get; set; }
    public Organization? Organization { get; set; }
    public Company? Company { get; set; }
    public LeadSource? LeadSource { get; set; }
    public LeadStatus? LeadStatus { get; set; }
    public Contact? ConvertedToContact { get; set; }
    public Contact? ReferredByContact { get; set; }
    public Deal? ConvertedToDeal { get; set; }
    public ICollection<TaskItem> TaskItems { get; set; } = new List<TaskItem>();
    public ICollection<Activity> Activities { get; set; } = new List<Activity>();
}
