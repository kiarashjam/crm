using ACI.Application.DTOs;
using ACI.Domain.Entities;

namespace ACI.Application.Interfaces;

/// <summary>A lead as a newsletter needs it: who to greet, where to write, and what the filters read.</summary>
/// <param name="Language">The language set on the lead; null: the workspace's.</param>
public sealed record NewsletterLead(
    Guid Id, string Name, string? Email, string Status, Guid? ConvertedToContactId, DateTime CreatedAtUtc, string? Language = null);

/// <summary>Of a newsletter's leads, those email may not go to.</summary>
/// <param name="DoNotContact">Leads marked do not contact: through their person contact, or a contact with their address.</param>
/// <param name="Suppressed">Addresses (normalised) the mail service reported: unsubscribed, bounced, invalid, complained, or an erased person's.</param>
/// <param name="Booked">Leads with a meeting asked for or confirmed and still to come: inviting them to book again would be odd.</param>
public sealed record NewsletterUnreachable(IReadOnlySet<Guid> DoNotContact, IReadOnlySet<string> Suppressed, IReadOnlySet<Guid> Booked);

/// <summary>Newsletters to leads: who they go to, and each send's record.</summary>
public interface ILeadNewsletterRepository
{
    /// <summary>The workspace's leads the filters choose, oldest first, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<NewsletterLead>> LeadsAsync(Guid organizationId, NewsletterAudienceRequest filters, int take, CancellationToken ct = default);

    /// <summary>One of the workspace's leads, as a newsletter needs it.</summary>
    Task<NewsletterLead?> LeadAsync(Guid organizationId, Guid leadId, CancellationToken ct = default);

    /// <summary>Of these leads, those marked do not contact or with a meeting to come, and of their addresses, those suppressed.</summary>
    Task<NewsletterUnreachable> UnreachableAsync(Guid organizationId, IReadOnlyCollection<NewsletterLead> leads, CancellationToken ct = default);

    Task<LeadNewsletter?> GetAsync(Guid organizationId, Guid id, CancellationToken ct = default);

    /// <summary>
    /// Saves a new send. False when one with its id is there already: the same press sent
    /// twice, by whichever request got there second.
    /// </summary>
    Task<bool> TryAddAsync(LeadNewsletter newsletter, CancellationToken ct = default);

    Task SaveAsync(CancellationToken ct = default);
}

/// <summary>Meetings leads asked for on the workspace's website.</summary>
public interface IMeetingBookingRepository
{
    Task<MeetingBooking?> FindAsync(Guid organizationId, string bookingId, CancellationToken ct = default);

    /// <summary>One of the workspace's meetings by its own id, tracked.</summary>
    Task<MeetingBooking?> GetAsync(Guid organizationId, Guid id, CancellationToken ct = default);

    /// <summary>A lead's meetings, the latest asked for first. Read only.</summary>
    Task<IReadOnlyList<MeetingBooking>> ForLeadAsync(Guid organizationId, Guid leadId, CancellationToken ct = default);

    /// <summary>Reads the meeting again as the database has it now: another request may have moved it on meanwhile.</summary>
    Task RefreshAsync(MeetingBooking booking, CancellationToken ct = default);

    void Add(MeetingBooking booking);
    Task SaveAsync(CancellationToken ct = default);

    /// <summary>
    /// The workspace's lead with this address: an open one first, else the latest. The
    /// person's own address, or an establishment's contact person's.
    /// </summary>
    Task<Lead?> LeadByEmailAsync(Guid organizationId, string email, CancellationToken ct = default);
}
