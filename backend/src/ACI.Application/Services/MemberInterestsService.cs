using System.Globalization;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace ACI.Application.Services;

/// <summary>
/// Members choosing their interests on the club's own website: the catalogue they choose from,
/// and what one member chose, posted by the website and kept on the member here.
/// </summary>
public interface IMemberInterestsService
{
    /// <summary>
    /// The member "interests" field's options in their families (empty when the club has no such
    /// field), and what a member named in the request has chosen. Anything not signed by the
    /// workspace's onboarding secret, within ten minutes, is refused with General.Unauthorized and
    /// nothing more said.
    /// </summary>
    Task<Result<InterestCatalogueDto>> CatalogueAsync(string body, string? timestamp, string? signature, CancellationToken ct = default);

    /// <summary>
    /// Replaces one member's interests with the options sent, and writes the change in the
    /// member's history. Sending the same again changes nothing. Signed as <see cref="CatalogueAsync"/>.
    /// </summary>
    Task<Result<MemberInterestsReceipt>> SetAsync(string body, string? timestamp, string? signature, CancellationToken ct = default);
}

/// <remarks>
/// <para>
/// The website signs its posts as it signs a meeting it reports (<see cref="MeetingBookingService"/>):
/// the HMAC-SHA256, with the workspace's onboarding secret, of <c>"{timestamp}.{body}"</c>, in
/// X-Cadence-Timestamp and X-Cadence-Signature-256. The organization in the body says whose secret
/// to check it with; until the signature is checked nothing else in the body is read.
/// </para>
/// <para>
/// A member is named by their id here (the surest: the handoff gave it to the website), else
/// the website's account id from a handoff, else their email. Whichever is sent first in that
/// order decides; when it names nobody, or more than one member (a couple sharing an address),
/// the post is refused rather than guessed, and changes nothing.
/// </para>
/// </remarks>
public sealed class MemberInterestsService : IMemberInterestsService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Error Refused = new("General.Unauthorized", "Unauthorized");

    private readonly IOrganizationRepository _organizations;
    private readonly IOnboardingRepository _onboarding;
    private readonly ICustomFieldRepository _fields;
    private readonly IWebsiteMemberLookup _members;
    private readonly ITenantContext _tenant;
    private readonly ILogger<MemberInterestsService> _logger;

    public MemberInterestsService(
        IOrganizationRepository organizations,
        IOnboardingRepository onboarding,
        ICustomFieldRepository fields,
        IWebsiteMemberLookup members,
        ITenantContext tenant,
        ILogger<MemberInterestsService> logger)
    {
        _organizations = organizations;
        _onboarding = onboarding;
        _fields = fields;
        _members = members;
        _tenant = tenant;
        _logger = logger;
    }

    public async Task<Result<InterestCatalogueDto>> CatalogueAsync(string body, string? timestamp, string? signature, CancellationToken ct = default)
    {
        if (await SignedAsync(body, timestamp, signature, ct) is not { } workspace) return Refused;
        using var acting = _tenant.ActFor(workspace.Id, workspace.OwnerUserId);
        if (Read<InterestCatalogueRequest>(body) is not { } request) return Errors.Body;

        var field = await FieldAsync(workspace, ct);
        var catalogue = field == null
            ? new InterestCatalogueDto(MemberInterests.Key, null, Array.Empty<CustomFieldOptionGroupDto>(), Array.Empty<string>(), Array.Empty<string>())
            : Catalogue(field);
        if (!Names(request)) return catalogue;

        var member = await MemberAsync(workspace.Id, request, ct);
        if (member.IsFailure) return member.Error;
        var chosen = field == null ? new List<string>() : await ChosenAsync(field, member.Value.Id, ct);
        return catalogue with { Member = new MemberInterestsDto(member.Value.Id, chosen) };
    }

    public async Task<Result<MemberInterestsReceipt>> SetAsync(string body, string? timestamp, string? signature, CancellationToken ct = default)
    {
        if (await SignedAsync(body, timestamp, signature, ct) is not { } workspace) return Refused;
        using var acting = _tenant.ActFor(workspace.Id, workspace.OwnerUserId);
        if (Read<SetMemberInterestsRequest>(body) is not { } request) return Errors.Body;
        if (request.Interests == null) return Errors.InterestsRequired;
        if (!Names(request)) return Errors.Who;

        var field = await FieldAsync(workspace, ct);
        if (field == null) return Errors.NotSetUp;

        // Each one as the catalogue spells it, once, in the catalogue's order; anything else is refused whole.
        var options = CustomFieldValues.Options(field);
        var unknown = new List<string>();
        var picked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sent in request.Interests)
        {
            var text = sent?.Trim() ?? "";
            if (text.Length == 0) continue;
            var option = options.FirstOrDefault(o => string.Equals(o, text, StringComparison.OrdinalIgnoreCase));
            if (option == null) unknown.Add(text.Length <= 60 ? text : text[..60] + "…");
            else picked.Add(option);
        }
        if (unknown.Count > 0) return Errors.Unknown(unknown);
        var wanted = options.Where(picked.Contains).ToList();

        var member = await MemberAsync(workspace.Id, request, ct);
        if (member.IsFailure) return member.Error;
        var who = member.Value;

        var had = await ChosenAsync(field, who.Id, ct);
        var added = wanted.Where(o => !had.Contains(o, StringComparer.OrdinalIgnoreCase)).ToList();
        var removed = had.Where(o => !wanted.Contains(o, StringComparer.OrdinalIgnoreCase)).ToList();
        if (added.Count == 0 && removed.Count == 0)
            return new MemberInterestsReceipt("unchanged", who.Id, had, Array.Empty<string>(), Array.Empty<string>());
        // As staff may not empty a required field that has a value, nor may the website.
        if (field.Required && wanted.Count == 0) return DomainErrors.CustomField.IsRequired(field.Label);

        var name = $"{who.FirstName} {who.LastName}".Trim();
        var line = new AuditEvent
        {
            Id = Guid.NewGuid(),
            OrganizationId = workspace.Id,
            OwnerUserId = who.OwnerUserId,
            EntityType = RecordTypes.Member,
            EntityId = who.Id,
            EntityLabel = Clip(name.Length == 0 ? null : name, 200),
            Action = "updated",
            Summary = Clip($"{field.Label} changed on the website: {Change(added, removed)}", 500)!,
            // Nobody on the team: the member, on the club's website, as the member portal's lines name them.
            ActorUserId = null,
            ActorName = Clip($"{(name.Length == 0 ? "A member" : name)} (club website)", 200)!,
            CreatedAtUtc = DateTime.UtcNow,
        };
        var rows = new Dictionary<CustomFieldDefinition, List<CustomFieldEntry>>
        {
            [field] = CustomFieldValues.Rows(field, JsonSerializer.SerializeToElement(wanted)),
        };
        if (!await _fields.ApplyEntriesAsync(RecordTypes.Member, who.Id, workspace.Id, workspace.OwnerUserId, rows, ct, line))
        {
            _logger.LogInformation("Member {MemberId}'s interests were saved by someone else at the same moment; the website's post changed nothing", who.Id);
            return DomainErrors.CustomField.ValuesConflict;
        }
        return new MemberInterestsReceipt("updated", who.Id, wanted, added, removed);
    }

    /// <summary>
    /// The workspace whose secret signed the body within the allowed skew; null for every way of
    /// being wrong, so a refusal says nothing about which check failed.
    /// </summary>
    private async Task<Organization?> SignedAsync(string body, string? timestamp, string? signature, CancellationToken ct)
    {
        if (OrganizationOf(body) is not Guid organizationId) return null;
        if (!long.TryParse(timestamp?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var sentAt)) return null;
        if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - sentAt) > (long)MeetingBookingService.MaxSkew.TotalSeconds) return null;
        var workspace = await _organizations.GetByIdAsync(organizationId, ct);
        if (workspace == null) return null;

        // Nobody signs in here: the secret names the workspace, which is read as its owner.
        using var acting = _tenant.ActFor(workspace.Id, workspace.OwnerUserId);
        var settings = await _onboarding.GetSettingsAsync(workspace.Id, ct);
        return !string.IsNullOrWhiteSpace(settings?.WebhookSecret) && WebhookSigning.IsSignature(settings.WebhookSecret, sentAt, body, signature)
            ? workspace
            : null;
    }

    /// <summary>The organization a body names, read alone: the rest is read only once the signature is checked.</summary>
    private static Guid? OrganizationOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("organizationId", out var org)
                && org.ValueKind == JsonValueKind.String
                && Guid.TryParse(org.GetString(), out var id)
                    ? id
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static T? Read<T>(string body) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The member "interests" field, when the club has one that holds several options.</summary>
    private async Task<CustomFieldDefinition?> FieldAsync(Organization workspace, CancellationToken ct) =>
        (await _fields.ListDefinitionsAsync(workspace.OwnerUserId, workspace.Id, RecordTypes.Member, ct))
            .FirstOrDefault(d => d.Key == MemberInterests.Key && d.Type == CustomFieldTypes.MultiSelect);

    private static InterestCatalogueDto Catalogue(CustomFieldDefinition field)
    {
        var sections = CustomFieldOptionGroups.Sections(field);
        return new InterestCatalogueDto(
            field.Key,
            field.Label,
            sections.Where(s => s.Name != null).Select(s => new CustomFieldOptionGroupDto(s.Name!, s.Options)).ToList(),
            sections.FirstOrDefault(s => s.Name == null).Options ?? Array.Empty<string>(),
            CustomFieldValues.Options(field));
    }

    /// <summary>The member's interests now, in the field's order.</summary>
    private async Task<List<string>> ChosenAsync(CustomFieldDefinition field, Guid memberId, CancellationToken ct)
    {
        var rows = (await _fields.EntriesAsync(RecordTypes.Member, new[] { memberId }, ct)).Where(e => e.FieldId == field.Id).ToList();
        var value = CustomFieldValues.Read(field, rows);
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Select(v => v.GetString()!).ToList() : new List<string>();
    }

    private static bool Names(WebsiteMemberRequest r) =>
        r.MemberId != null || !string.IsNullOrWhiteSpace(r.AccountId) || !string.IsNullOrWhiteSpace(r.Email);

    /// <summary>The one member the request names, by the surest way it sent.</summary>
    private async Task<Result<ClubMember>> MemberAsync(Guid organizationId, WebsiteMemberRequest r, CancellationToken ct)
    {
        if (r.MemberId is Guid id)
            return await _members.WithIdAsync(organizationId, id, ct) is { } byId ? byId : Errors.MemberNotFound;

        IReadOnlyList<ClubMember> found;
        if (!string.IsNullOrWhiteSpace(r.AccountId))
        {
            var account = r.AccountId.Trim();
            if (account.Length > 200) return Errors.MemberNotFound;
            found = await _members.WithAccountAsync(organizationId, account, ct);
        }
        else
        {
            var email = r.Email!.Trim();
            if (email.Length > 256 || !ValidationHelper.IsValidEmail(email)) return Errors.Email;
            found = await _members.WithEmailAsync(organizationId, email, ct);
        }
        return found.Count switch
        {
            0 => Errors.MemberNotFound,
            1 => Result.Success(found[0]),
            _ => Errors.Ambiguous,
        };
    }

    /// <summary>"added Golf, Wine; removed Cigars &amp; spirits".</summary>
    private static string Change(IReadOnlyList<string> added, IReadOnlyList<string> removed)
    {
        var parts = new List<string>();
        if (added.Count > 0) parts.Add("added " + string.Join(", ", added));
        if (removed.Count > 0) parts.Add("removed " + string.Join(", ", removed));
        return string.Join("; ", parts);
    }

    private static string? Clip(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>What the website is told when a signed post cannot be done; each says how to put it right.</summary>
    private static class Errors
    {
        public static readonly Error Body = new("MemberInterests.Body",
            "The body is JSON with organizationId, a member (memberId, accountId or email) and interests, a list of texts.");

        public static readonly Error InterestsRequired = new("MemberInterests.Interests",
            "interests is the list of options the member chose ([] for none).");

        public static readonly Error Who = new("MemberInterests.Who", "memberId, accountId or email is required.");

        public static readonly Error Email = new("MemberInterests.Email", "email is not an email address.");

        public static readonly Error NotSetUp = new("MemberInterests.Field.NotFound",
            "This club has no member interests to choose from yet (a multiple choice field with the key \"interests\").");

        public static readonly Error MemberNotFound = new("MemberInterests.Member.NotFound", "No member of this club matches.");

        // ".Conflict" is what maps this to 409: the member is there, but not told apart from another.
        public static readonly Error Ambiguous = new("MemberInterests.Member.Ambiguous.Conflict",
            "More than one member of this club matches; send memberId instead.");

        public static Error Unknown(IReadOnlyList<string> options) => new("MemberInterests.UnknownOption",
            $"Not in the catalogue: {string.Join(", ", options.Take(10))}{(options.Count > 10 ? $" and {options.Count - 10} more" : "")}. Nothing was changed.");
    }
}
