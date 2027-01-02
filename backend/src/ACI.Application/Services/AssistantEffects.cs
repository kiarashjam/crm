using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using ACI.Application.Common;
using ACI.Application.Configuration;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using Microsoft.Extensions.Options;

namespace ACI.Application.Services;

/// <summary>What a change would lead to, for the question that Claude puts to the person before making it.</summary>
public interface IAssistantEffects
{
    /// <summary>Works it out and saves nothing. A change that would be refused is refused here, in the same words.</summary>
    /// <param name="json">How a request's body is read here: a field sent as null is not one left out.</param>
    Task<Result<AssistantEffectsAnswer>> OfAsync(Guid userId, Guid organizationId, AssistantEffectsQuery query, JsonSerializerOptions json, CancellationToken ct = default);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantEffectsQuery
{
    /// <summary>lead_step, new_lead, deal, booking, booking_change, event_signup, event_sign_off, check_in, check_in_back, renewal_mark, member_tag, meeting_answer or task_day.</summary>
    public string? Change { get; init; }

    /// <summary>The lead, deal, booking, event, member, visit, meeting or task; left out for a new lead, deal, booking or visit, and for a renewal.</summary>
    public Guid? Id { get; init; }

    /// <summary>The change itself, as it is sent to its own address; { "answer": "approve" } or "decline" for a meeting.</summary>
    public JsonElement? Values { get; init; }
}

/// <param name="StatusBefore">The lead's status, the deal's stage; null for something new.</param>
/// <param name="Tells">The colleagues whose bell rings.</param>
/// <param name="Also">What else follows: a deposit, an email of the website's.</param>
/// <param name="SendsEmail">Whether email goes out from here at all. If not, what the rules write waits, and nobody has it.</param>
public sealed record AssistantEffectsAnswer(
    string? StatusBefore, string? StatusAfter, IReadOnlyList<AutomationForecast> Rules, IReadOnlyList<string> Tells, IReadOnlyList<AlsoForeseen> Also, bool SendsEmail);

/// <inheritdoc cref="IAssistantEffects"/>
public sealed class AssistantEffects : IAssistantEffects
{
    /// <summary>Each change: the module it belongs to, the rights of which its own address asks one, and whether it is made to something there is.</summary>
    private static readonly Dictionary<string, (string? Module, string[] Rights, bool? Id)> Changes = new()
    {
        ["lead_step"] = (WorkspaceModules.Sales, [MemberPermissions.EditRecords], true),
        ["new_lead"] = (WorkspaceModules.Sales, [MemberPermissions.EditRecords], false),
        ["deal"] = (WorkspaceModules.Sales, [MemberPermissions.EditRecords], null),
        ["booking"] = (WorkspaceModules.Club, [MemberPermissions.FrontDesk], false),
        ["event_signup"] = (WorkspaceModules.Club, [MemberPermissions.ClubMembers, MemberPermissions.FrontDesk], true),
        ["check_in"] = (WorkspaceModules.Club, [MemberPermissions.FrontDesk], false),
        ["check_in_back"] = (WorkspaceModules.Club, [MemberPermissions.FrontDesk], true),
        ["meeting_answer"] = (WorkspaceModules.Sales, [MemberPermissions.EditRecords], true),
        ["task_day"] = (null, [MemberPermissions.EditRecords], null),
        // Nothing follows from these by itself: no rule starts, no bell rings. They are asked so that nobody reads a question about what they may not change.
        ["booking_change"] = (WorkspaceModules.Club, [MemberPermissions.FrontDesk], true),
        ["event_sign_off"] = (WorkspaceModules.Club, [MemberPermissions.ClubMembers, MemberPermissions.FrontDesk], true),
        ["renewal_mark"] = (WorkspaceModules.Club, [MemberPermissions.ClubMembers], false),
        ["member_tag"] = (WorkspaceModules.Club, [MemberPermissions.ClubMembers], true),
    };

    private readonly ILeadService _leads;
    private readonly IDealService _deals;
    private readonly IDealRepository _dealRepository;
    private readonly IMeetingBookingService _meetings;
    private readonly IClubReservations _bookings;
    private readonly IClubEvents _events;
    private readonly IClubService _club;
    private readonly ITaskService _tasks;
    private readonly IAutomationEngine _rules;
    private readonly IWorkspaceModules _modules;
    private readonly IPermissionService _permissions;
    private readonly IOrganizationRepository _organizations;
    private readonly EmailSettings _email;

    public AssistantEffects(
        ILeadService leads, IDealService deals, IDealRepository dealRepository, IMeetingBookingService meetings, IClubReservations bookings, IClubEvents events, IClubService club,
        ITaskService tasks, IAutomationEngine rules, IWorkspaceModules modules, IPermissionService permissions, IOrganizationRepository organizations, IOptions<EmailSettings> email)
    {
        _leads = leads;
        _deals = deals;
        _dealRepository = dealRepository;
        _meetings = meetings;
        _bookings = bookings;
        _events = events;
        _club = club;
        _tasks = tasks;
        _rules = rules;
        _modules = modules;
        _permissions = permissions;
        _organizations = organizations;
        _email = email.Value;
    }

    public async Task<Result<AssistantEffectsAnswer>> OfAsync(Guid userId, Guid organizationId, AssistantEffectsQuery query, JsonSerializerOptions json, CancellationToken ct = default)
    {
        var change = (query.Change ?? "").Trim().ToLowerInvariant();
        if (!Changes.TryGetValue(change, out var of)) return DomainErrors.AssistantDoor.UnknownChoice("change", query.Change ?? "", Changes.Keys);
        if (of.Module != null && !await _modules.IsOnAsync(organizationId, of.Module, ct)) return DomainErrors.Modules.Off(of.Module);
        var rights = await _permissions.PermissionsAsync(userId, organizationId, ct);
        if (!of.Rights.Any(rights.Contains)) return DomainErrors.Permission.Missing(of.Rights[0]);
        if (of.Id is bool needed && needed != query.Id.HasValue)
            return DomainErrors.AssistantDoor.Unanswerable(needed ? $"Give the \"id\" of what {change} changes." : $"{change} is for something new, so it takes no \"id\".");

        var members = await _organizations.GetMembersAsync(organizationId, ct);
        var id = query.Id ?? Guid.Empty;
        Result<Foreseen> foreseen;
        try
        {
            if (NotForClaude(change, query, json) is { } inTheApp) return inTheApp;
            if (change == "check_in" && Read<VisitWriteRequest>(query, json).NotForClaude(await _club.VenuesAsync(organizationId, ct)) is { } visit) return visit;
            if (change is "event_signup" or "event_sign_off" && await _events.GetAsync(organizationId, id, ct) is { IsSuccess: true } ev && ev.Value.NotForClaude() is { } closed) return closed;
            foreseen = change switch
            {
                "lead_step" => await _leads.ForeseeUpdateAsync(id, userId, organizationId, Read<UpdateLeadRequest>(query, json), ct),
                "new_lead" => await _leads.ForeseeCreateAsync(userId, organizationId, Read<CreateLeadRequest>(query, json), ct),
                "deal" when query.Id == null => await _deals.ForeseeCreateAsync(userId, organizationId, Read<CreateDealRequest>(query, json), ct),
                "deal" => await _deals.ForeseeUpdateAsync(id, userId, organizationId, Read<UpdateDealRequest>(query, json), ct),
                "booking" => await _bookings.ForeseeCreateAsync(organizationId, Read<ReservationWriteRequest>(query, json), rights.Contains(MemberPermissions.ManageMoney), ct),
                "event_signup" => await _events.ForeseeRegistrationAsync(organizationId, id, Read<RegisterForEventRequest>(query, json), ct),
                "check_in" => (await _club.ForeseeCheckInAsync(organizationId, Read<VisitWriteRequest>(query, json), ct))
                    .Map(f => rights.Contains(MemberPermissions.DeleteRecords) ? f : f with { Also = [.. f.Also, new("for_good")] }),
                "check_in_back" when !rights.Contains(MemberPermissions.DeleteRecords) => DomainErrors.Permission.Missing(MemberPermissions.DeleteRecords),
                "check_in_back" => await _club.ForeseeTakeBackAsync(id, organizationId, ct),
                "meeting_answer" => await MeetingAsync(id, userId, organizationId, Read<MeetingAnswer>(query, json).Answer, ct),
                "booking_change" or "event_sign_off" or "renewal_mark" or "member_tag" => new Foreseen(query, null, null),
                _ when query.Id == null => WhenOverdue(await _tasks.ForeseeCreateAsync(userId, organizationId, Read<CreateTaskRequest>(query, json), ct), members),
                _ => WhenOverdue(await _tasks.ForeseeUpdateAsync(id, userId, organizationId, Read<UpdateTaskRequest>(query, json), ct), members),
            };
        }
        catch (JsonException)
        {
            return DomainErrors.AssistantDoor.Unanswerable($"\"values\" has to hold what {change} is sent with.");
        }
        catch (ValidationException wrong)
        {
            return DomainErrors.AssistantDoor.Unanswerable(wrong.Message);
        }
        if (foreseen.IsFailure) return foreseen.Error;

        var told = foreseen.Value.Tells is Guid who && who != userId ? members.FirstOrDefault(m => m.UserId == who)?.User.Name : null;
        var rules = new List<AutomationForecast>();
        foreach (var (trigger, evt) in foreseen.Value.Events)
            rules.AddRange(await _rules.ForecastAsync(trigger, evt, foreseen.Value.Record, foreseen.Value.AtUtc, ct));
        var also = foreseen.Value.Also.ToList();
        // After the rules, for one of them can give the deal to somebody else at once.
        if (change == "deal" && query.Id != null && !_dealRepository.WouldSee((Deal)foreseen.Value.Record, userId, organizationId)) also.Add(new("out_of_sight"));
        if (foreseen.Value.Posted && !string.IsNullOrWhiteSpace((await _organizations.GetByIdAsync(organizationId, ct))?.OutboundWebhookUrl)) also.Add(new("webhook"));
        return new AssistantEffectsAnswer(foreseen.Value.Before, foreseen.Value.After, rules, told == null ? [] : [told], also, _email.CanSend);
    }

    /// <summary>What the change's own address refuses to Claude, it is refused when it asks as well (AssistantWorkChanges, AssistantClubChanges).</summary>
    private static Error? NotForClaude(string change, AssistantEffectsQuery query, JsonSerializerOptions json) => change switch
    {
        "lead_step" => Read<UpdateLeadRequest>(query, json).NotForClaude(),
        "new_lead" => Read<CreateLeadRequest>(query, json).NotForClaude(),
        "deal" when query.Id != null => Read<UpdateDealRequest>(query, json).NotForClaude(),
        "task_day" when query.Id != null => Read<UpdateTaskRequest>(query, json).NotForClaude(),
        "booking" => Read<ReservationWriteRequest>(query, json).NotForClaude(isNew: true),
        "booking_change" => Read<ReservationWriteRequest>(query, json).NotForClaude(isNew: false),
        "event_sign_off" => Read<RegistrationStatusRequest>(query, json).NotForClaude(),
        "renewal_mark" => Read<RenewalStageRequest>(query, json).NotForClaude(settled: false),
        _ => null,
    };

    private sealed record MeetingAnswer(string? Answer);

    /// <summary>The change as its own address reads and checks it.</summary>
    private static T Read<T>(AssistantEffectsQuery query, JsonSerializerOptions json) where T : class
    {
        var value = query.Values is { ValueKind: JsonValueKind.Object } values ? values.Deserialize<T>(json) : null;
        if (value == null) throw new JsonException();
        Validator.ValidateObject(value, new ValidationContext(value), validateAllProperties: true);
        return value;
    }

    private async Task<Result<Foreseen>> MeetingAsync(Guid id, Guid userId, Guid organizationId, string? answer, CancellationToken ct) => answer?.Trim().ToLowerInvariant() switch
    {
        "approve" => await _meetings.ForeseeDecisionAsync(organizationId, userId, id, approve: true, ct),
        "decline" => await _meetings.ForeseeDecisionAsync(organizationId, userId, id, approve: false, ct),
        _ => DomainErrors.AssistantDoor.UnknownChoice("answer", answer ?? "", ["approve", "decline"]),
    };

    /// <summary>A task still open when its time has passed is told to the rules as overdue (TaskReminderBackgroundService).</summary>
    private static Result<Foreseen> WhenOverdue(Result<Foreseen> change, IReadOnlyList<OrganizationMember> members) => change.Map(foreseen =>
    {
        var task = (TaskItem)foreseen.Record;
        if (TaskReminderPolicy.IsClosed(task) || task.DueDateUtc is not DateTime due) return foreseen;
        return foreseen with
        {
            Events = [(AutomationCatalog.TaskOverdue, TaskReminderPolicy.Overdue(task, TaskReminderPolicy.RecipientId(task, m => members.Any(x => x.UserId == m))))],
            AtUtc = due > DateTime.UtcNow ? due : null,
        };
    });
}
