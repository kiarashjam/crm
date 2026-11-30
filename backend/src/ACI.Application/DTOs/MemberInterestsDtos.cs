namespace ACI.Application.DTOs;

/// <summary>
/// How the workspace's website names one of the club's members, in the member-interests posts
/// below. Each way is tried in this order, and the first one sent decides: <see cref="MemberId"/>,
/// else <see cref="AccountId"/>, else <see cref="Email"/>.
/// </summary>
public abstract class WebsiteMemberRequest
{
    /// <summary>The workspace; its onboarding secret signs the post.</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>
    /// The member's id here: the handoff's <c>membership.clubMemberId</c>, which the website gets
    /// when a new member is handed over. The surest way.
    /// </summary>
    public Guid? MemberId { get; set; }

    /// <summary>
    /// The website's own id for the member's account, as it reported it on a handoff that added
    /// the member here (<c>account_created</c> or <c>account_existing</c>).
    /// </summary>
    public string? AccountId { get; set; }

    /// <summary>The member's email, when exactly one member of the club has it (a couple may share one).</summary>
    public string? Email { get; set; }
}

/// <summary>
/// What the website posts to /api/public/member-interests/catalogue, signed with the
/// workspace's onboarding secret: the interests its members choose from. Naming a member is
/// optional; when one is named, the answer also says what they have chosen.
/// </summary>
public sealed class InterestCatalogueRequest : WebsiteMemberRequest
{
}

/// <summary>
/// What the website posts to /api/public/member-interests, signed with the workspace's
/// onboarding secret: one member's interests, all of them, replacing what they had.
/// </summary>
public sealed class SetMemberInterestsRequest : WebsiteMemberRequest
{
    /// <summary>The options the member chose, as the catalogue spells them (letter case aside); [] for none.</summary>
    public List<string?>? Interests { get; set; }
}

/// <summary>The interests a club's members choose from, in families, as the website shows them.</summary>
/// <param name="Key">"interests", the field's key.</param>
/// <param name="Label">The field's label ("Interests"); null when the club has no such field, and every list is empty.</param>
/// <param name="Families">Each family with options, in order; its options in the field's order.</param>
/// <param name="OtherOptions">Options in no family, shown after the families (all of them when there are no families).</param>
/// <param name="Options">Every option, in the field's order.</param>
/// <param name="Member">What the member named in the request has chosen; null when none was named.</param>
public sealed record InterestCatalogueDto(
    string Key,
    string? Label,
    IReadOnlyList<CustomFieldOptionGroupDto> Families,
    IReadOnlyList<string> OtherOptions,
    IReadOnlyList<string> Options,
    MemberInterestsDto? Member = null);

/// <param name="Interests">Their interests, in the field's order.</param>
public sealed record MemberInterestsDto(Guid MemberId, IReadOnlyList<string> Interests);

/// <summary>What the CRM did with a member's interests.</summary>
/// <param name="Result">"updated", or "unchanged" when they already had exactly these.</param>
/// <param name="Interests">Their interests now, in the field's order, as the catalogue spells them.</param>
/// <param name="Added">Chosen now and not before.</param>
/// <param name="Removed">Had before and not chosen now.</param>
public sealed record MemberInterestsReceipt(
    string Result,
    Guid MemberId,
    IReadOnlyList<string> Interests,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed);
