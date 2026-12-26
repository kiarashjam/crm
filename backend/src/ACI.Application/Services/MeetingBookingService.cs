using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace ACI.Application.Services;

/// <summary>
/// Meetings leads ask for on the workspace's website (with the link from a newsletter, or
/// without one), reported back here and put on the lead, where the team approves or declines
/// them.
/// </summary>
public interface IMeetingBookingService
{
    /// <summary>
    /// A request, the team's answer to it or a cancellation the website posted, with its raw
    /// body and the two signing headers. Anything not signed by the workspace's onboarding
    /// secret, within ten minutes, is refused with General.Unauthorized and nothing more said.
    /// </summary>
    Task<Result<MeetingReportReceipt>> ReportAsync(string body, string? timestamp, string? signature, CancellationToken ct = default);

    /// <summary>The meetings a lead asked for on the website, the latest first.</summary>
    Task<Result<IReadOnlyList<LeadMeetingDto>>> ForLeadAsync(Guid organizationId, Guid userId, Guid leadId, CancellationToken ct = default);

    /// <summary>
    /// The team's answer to a request: the website is told first (it holds the slot, and it
    /// writes to the person: the confirmation, or that the time could not be taken), and only
    /// once it has taken the answer does the meeting change here.
    /// </summary>
    Task<Result<MeetingDecisionDto>> DecideAsync(Guid organizationId, Guid userId, Guid id, bool approve, CancellationToken ct = default);

    /// <summary>What this answer would lead to, or why it could not be given; the website is not asked, and nothing is saved.</summary>
    Task<Result<Foreseen>> ForeseeDecisionAsync(Guid organizationId, Guid userId, Guid id, bool approve, CancellationToken ct = default);
}

/// <remarks>
/// <para>
/// The website signs its post as the CRM signs its handoffs (<see cref="WebhookSigning"/>): the
/// HMAC-SHA256, with the workspace's onboarding secret, of <c>"{timestamp}.{body}"</c>. The
/// organization in the body says whose secret to check it with; until the signature is
/// checked, nothing is read or written for it but its settings.
/// </para>
/// <para>
/// The meeting goes on the lead named by its id, else the lead with its email, else a new
/// lead. It is written on the lead's timeline as a meeting at the time it is asked for, so
/// it shows on the calendar there, with the code and what the person wrote, and the lead's
/// owner is told. One row per booking the website names makes a report sent again change
/// nothing.
/// </para>
/// <para>
/// A meeting starts as a request ("requested"): the owner is told there is one to answer,
/// and the lead's pipeline is left alone. Approved ("booked"), the pipeline records the
/// meeting (a lead past that step keeps its pipeline as it is); declined, or cancelled
/// later, the timeline says so. The answer is given here (<see cref="DecideAsync"/>, which
/// tells the website with a signed <c>meeting.decision</c> event on the address handoffs go
/// to) or on the website's own console; either way the website reports where the meeting
/// stands, and a meeting only ever moves forward: requested, then booked, then cancelled, or
/// requested, then declined. A website from before requests reports "booked" at once.
/// </para>
/// </remarks>
public sealed class MeetingBookingService : IMeetingBookingService
{
    /// <summary>How far the website's clock may be from ours, either way, for its post to count.</summary>
    public static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(10);

    /// <summary>The event that carries the team's answer to the website, on the address handoffs go to.</summary>
    public const string DecisionEvent = "meeting.decision";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IMeetingBookingRepository _bookings;
    private readonly IOrganizationRepository _organizations;
    private readonly IOnboardingRepository _onboarding;
    private readonly ILeadRepository _leads;
    private readonly ILeadService _leadService;
    private readonly ILeadStatusSync _statusSync;
    private readonly IActivityRepository _activities;
    private readonly INotificationService _notifications;
    private readonly INotificationRepository _sentNotifications;
    private readonly ITenantContext _tenant;
    private readonly IWebhookTransport _transport;
    private readonly ILogger<MeetingBookingService> _logger;

    public MeetingBookingService(
        IMeetingBookingRepository bookings,
        IOrganizationRepository organizations,
        IOnboardingRepository onboarding,
        ILeadRepository leads,
        ILeadService leadService,
        ILeadStatusSync statusSync,
        IActivityRepository activities,
        INotificationService notifications,
        INotificationRepository sentNotifications,
        ITenantContext tenant,
        IWebhookTransport transport,
        ILogger<MeetingBookingService> logger)
    {
        _bookings = bookings;
        _organizations = organizations;
        _onboarding = onboarding;
        _leads = leads;
        _leadService = leadService;
        _statusSync = statusSync;
        _activities = activities;
        _notifications = notifications;
        _sentNotifications = sentNotifications;
        _tenant = tenant;
        _transport = transport;
        _logger = logger;
    }

    private static readonly Error Refused = new("General.Unauthorized", "Unauthorized");

    public async Task<Result<MeetingReportReceipt>> ReportAsync(string body, string? timestamp, string? signature, CancellationToken ct = default)
    {
        // ── Who is asking: the same refusal for every way of being wrong ──
        MeetingReportRequest? report;
        try
        {
            report = JsonSerializer.Deserialize<MeetingReportRequest>(body, Json);
        }
        catch (JsonException)
        {
            return Refused;
        }
        if (report?.OrganizationId is not Guid organizationId) return Refused;
        if (!long.TryParse(timestamp?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var sentAt)) return Refused;
        if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - sentAt) > (long)MaxSkew.TotalSeconds) return Refused;
        var workspace = await _organizations.GetByIdAsync(organizationId, ct);
        if (workspace == null) return Refused;

        // Nobody signs in here: the secret named the workspace, and the meeting is written as its owner.
        using var acting = _tenant.ActFor(workspace.Id, workspace.OwnerUserId);
        var settings = await _onboarding.GetSettingsAsync(workspace.Id, ct);
        if (string.IsNullOrWhiteSpace(settings?.WebhookSecret) || !WebhookSigning.IsSignature(settings.WebhookSecret, sentAt, body, signature))
            return Refused;

        // ── What it says ──
        if (Problem(report) is { } problem) return problem;
        var bookingId = report.BookingId!.Trim();
        var reported = report.Status!.Trim().ToLowerInvariant();
        // A test email's invitation (no lead): the website may take the booking; the CRM records nothing.
        if (report.LeadId == Guid.Empty) return new MeetingReportReceipt("test", null, null);

        var site = Site(settings.BookingPageUrl);
        var existing = await _bookings.FindAsync(workspace.Id, bookingId, ct);
        if (existing != null)
        {
            // Claimed by an earlier report that did not finish (it failed, or the website gave up
            // waiting): this one, the website's retry, finishes it.
            var finished = false;
            if (existing.ActivityId == null)
            {
                var claimedFor = await _leads.GetByIdAsync(existing.LeadId, workspace.OwnerUserId, workspace.Id, CancellationToken.None);
                if (claimedFor == null) return new MeetingReportReceipt("unchanged", existing.LeadId, null);
                await CompleteAsync(workspace, existing, claimedFor, report, site, created: false);
                finished = true;
            }
            // Where it stands now, if that is further on than what is recorded: a request
            // approved or declined, a meeting cancelled. Anything else is a repeat.
            if (Follows(existing.Status, reported))
            {
                await MoveAsync(workspace, existing, reported, report, decidedBy: null);
                return new MeetingReportReceipt(ResultOf(reported), existing.LeadId, existing.ActivityId);
            }
            return new MeetingReportReceipt(finished ? ResultOf(existing.Status) : "unchanged", existing.LeadId, existing.ActivityId);
        }

        // Someone the CRM does not know becomes a lead when they ask to meet, not when all
        // that is reported of them is a meeting that will not happen.
        var (lead, created) = await LeadAsync(workspace, report, site, reported, ct);
        if (lead == null) return new MeetingReportReceipt("unchanged", null, null);

        var now = DateTime.UtcNow;
        var starts = report.StartsAt!.Value;
        var booking = new MeetingBooking
        {
            Id = Guid.NewGuid(),
            OrganizationId = workspace.Id,
            LeadId = lead.Id,
            BookingId = bookingId,
            Code = Clip(Blank(report.Code), 16),
            StartsAtUtc = starts.UtcDateTime,
            OffsetMinutes = (int)starts.Offset.TotalMinutes,
            DurationMinutes = report.DurationMinutes,
            MeetingType = Blank(report.MeetingType) == null ? null : KindOf(report.MeetingType).Key,
            Place = Clip(Blank(report.Place), 300),
            Status = reported,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        _bookings.Add(booking);
        try
        {
            // The claim: a report sent twice at once finds the booking (unique per workspace) and stops here.
            await _bookings.SaveAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (await _bookings.FindAsync(workspace.Id, bookingId, CancellationToken.None) is not { } first) throw;
            _logger.LogInformation(ex, "Meeting booking {BookingId} was reported twice at once; the second report changed nothing", bookingId);
            return new MeetingReportReceipt("unchanged", first.LeadId, first.ActivityId);
        }

        await CompleteAsync(workspace, booking, lead, report, site, created);
        return new MeetingReportReceipt(ResultOf(reported), lead.Id, booking.ActivityId, created);
    }

    /// <summary>What a report's receipt calls each status.</summary>
    private static string ResultOf(string status) => status switch
    {
        MeetingBookingStatuses.Requested => "requested",
        MeetingBookingStatuses.Booked => "recorded",
        MeetingBookingStatuses.Declined => "declined",
        _ => "cancelled",
    };

    /// <summary>
    /// A meeting only moves forward: requested, then booked, then cancelled; or requested, then
    /// declined. A late or repeated report of an earlier step changes nothing.
    /// </summary>
    private static bool Follows(string current, string next)
    {
        static int Step(string status) => status switch
        {
            MeetingBookingStatuses.Requested => 0,
            MeetingBookingStatuses.Booked => 1,
            _ => 2,
        };
        return Step(next) > Step(current);
    }

    // ── On the lead's page ────────────────────────────────────────────────────

    public async Task<Result<IReadOnlyList<LeadMeetingDto>>> ForLeadAsync(Guid organizationId, Guid userId, Guid leadId, CancellationToken ct = default)
    {
        if (await _leads.GetByIdAsync(leadId, userId, organizationId, ct) == null) return NoSuchMeeting;
        var meetings = await _bookings.ForLeadAsync(organizationId, leadId, ct);
        return meetings.Select(ToDto).ToList();
    }

    private static readonly Error NoSuchMeeting = new("Meeting.NotFound", "There is no such meeting.");

    private static LeadMeetingDto ToDto(MeetingBooking b) => new(
        b.Id, b.LeadId, b.Code, DateTime.SpecifyKind(b.StartsAtUtc, DateTimeKind.Utc), b.OffsetMinutes, b.DurationMinutes,
        b.MeetingType, b.Place, b.Status, DateTime.SpecifyKind(b.CreatedAtUtc, DateTimeKind.Utc),
        b.DecidedAtUtc is DateTime decided ? DateTime.SpecifyKind(decided, DateTimeKind.Utc) : null);

    /// <summary>A request to answer: its lead, and the website that takes the answer; no website once this is its answer already.</summary>
    private sealed record Request(MeetingBooking Booking, Lead Lead, Uri? Site, string Secret);

    private async Task<Result<Request>> RequestAsync(Guid organizationId, Guid userId, Guid id, bool approve, CancellationToken ct)
    {
        var booking = await _bookings.GetAsync(organizationId, id, ct);
        // Whoever can open the lead answers for it; nobody else learns the meeting exists.
        if (booking == null || await _leads.GetByIdAsync(booking.LeadId, userId, organizationId, ct) is not { } lead) return NoSuchMeeting;

        // Pressed twice, or answered the same way a moment ago: that is the answer already.
        if (booking.Status == Answer(approve)) return new Request(booking, lead, null, "");
        if (booking.Status != MeetingBookingStatuses.Requested)
            return new Error("Meeting.AlreadyProcessed", "This request has already been answered.");
        if (approve && booking.StartsAtUtc < DateTime.UtcNow)
            return new Error("Meeting.Past", "This meeting's time has passed, so it can no longer be approved. Decline it, and the person is asked to choose another time.");

        var settings = await _onboarding.GetSettingsAsync(organizationId, ct);
        if (WebsiteOf(settings) is not { } url)
            return new Error("Meeting.NotSetUp", "Set up Welcome & portal in Settings first: the website's address and its signing secret. The answer is sent to the website, which writes to the person.");
        return new Request(booking, lead, url, settings!.WebhookSecret!);
    }

    /// <summary>Where the answer to a request goes; null while the workspace is not connected to a website, and so cannot answer any.</summary>
    public static Uri? WebsiteOf(OnboardingSettings? settings) =>
        !string.IsNullOrWhiteSpace(settings?.WebhookUrl) && !string.IsNullOrWhiteSpace(settings.WebhookSecret)
            && Uri.TryCreate(settings.WebhookUrl.Trim(), UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url : null;

    private static string Answer(bool approve) => approve ? MeetingBookingStatuses.Booked : MeetingBookingStatuses.Declined;

    public async Task<Result<Foreseen>> ForeseeDecisionAsync(Guid organizationId, Guid userId, Guid id, bool approve, CancellationToken ct = default)
    {
        var asked = await RequestAsync(organizationId, userId, id, approve, ct);
        if (asked.IsFailure) return asked.Error;
        var (booking, lead, site, _) = asked.Value;
        var before = lead.Status;
        if (site == null) return new Foreseen(lead, before, before) { Also = [new("answered_already")] };
        if (await _organizations.GetByIdAsync(organizationId, ct) is not { } workspace) return NoSuchMeeting;

        var owner = await OwnerAsync(workspace, lead, ct);
        AutomationEvent? moved = null;
        if (approve && Pipeline(lead.PipelineState, Starts(booking), cancelled: false) is { } state && state != lead.PipelineState)
        {
            lead.PipelineState = state;
            moved = await _statusSync.ForeseeAsync(lead, owner, ct);
        }
        return new Foreseen(lead, before, lead.Status)
        {
            Events = moved == null ? [] : [(AutomationCatalog.LeadStatusChanged, moved)],
            Tells = owner,
            Also = [new(approve ? "website_confirms" : "website_declines", LeadKindRules.PersonOf(lead).Name ?? lead.Name)],
        };
    }

    public async Task<Result<MeetingDecisionDto>> DecideAsync(Guid organizationId, Guid userId, Guid id, bool approve, CancellationToken ct = default)
    {
        var asked = await RequestAsync(organizationId, userId, id, approve, ct);
        if (asked.IsFailure) return asked.Error;
        var (booking, _, site, secret) = asked.Value;
        if (site == null) return new MeetingDecisionDto(ToDto(booking), Emailed: false, Already: true);
        var wanted = Answer(approve);

        // The website first: it holds the slot and writes to the person. Nothing changes here
        // until it has taken the answer, so the two never say different things.
        var now = DateTime.UtcNow;
        var eventId = Guid.NewGuid();
        var body = JsonSerializer.Serialize(new
        {
            eventName = DecisionEvent,
            payload = new { version = 1, bookingId = booking.BookingId, decision = approve ? "approve" : "decline" },
            sentAtUtc = now,
            id = eventId,
            organizationId,
            occurredAtUtc = now,
        });
        var answer = await _transport.PostAsync(site, body, OnboardingService.Headers(DecisionEvent, eventId, secret, body), ct);
        if (!answer.Succeeded)
        {
            _logger.LogWarning("Meeting booking {BookingId}: the website did not take the answer ({Status} {Error})", booking.BookingId, answer.StatusCode, answer.Error);
            return answer.StatusCode switch
            {
                // Answered there meanwhile (on the website's own console), or its time has just
                // passed: the website's report brings the meeting here up to date.
                409 => new Error("Meeting.AlreadyProcessed", "The website says this request has already been answered. Reload the page in a moment to see how."),
                404 => new Error("Meeting.SiteUnknown", "The website no longer knows this request, so it could not be answered."),
                _ => new Error("Meeting.SendFailed", "The website could not be reached, so nothing was changed and nobody was written to. Try again in a moment."),
            };
        }
        var (taken, emailed) = Said(answer.Body, wanted);
        if (!taken)
        {
            // A website from before requests answers 200 to an event it does not know.
            _logger.LogWarning("Meeting booking {BookingId}: the website answered, but did not take the answer", booking.BookingId);
            return new Error("Meeting.SiteOutdated", "The website does not take answers to meeting requests yet: it has to be updated first. Nothing was changed.");
        }

        // The website reports where the meeting stands too, and may have got here first.
        await _bookings.RefreshAsync(booking, CancellationToken.None);
        if (booking.Status == MeetingBookingStatuses.Requested)
        {
            var workspace = await _organizations.GetByIdAsync(organizationId, CancellationToken.None);
            if (workspace != null) await MoveAsync(workspace, booking, wanted, report: null, decidedBy: userId);
        }
        else if (booking.Status == wanted && booking.DecidedByUserId == null)
        {
            booking.DecidedByUserId = userId;
            await _bookings.SaveAsync(CancellationToken.None);
        }
        return new MeetingDecisionDto(ToDto(booking), emailed);
    }

    /// <summary>
    /// What the website answered: whether it took the decision (it says where the meeting now
    /// stands) and whether it wrote to the person.
    /// </summary>
    private static (bool Taken, bool Emailed) Said(string? body, string wanted)
    {
        try
        {
            using var said = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var root = said.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (false, false);
            var status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            var emailed = root.TryGetProperty("emailed", out var e) && e.ValueKind == JsonValueKind.True;
            return (string.Equals(status, wanted, StringComparison.OrdinalIgnoreCase), emailed);
        }
        catch (JsonException)
        {
            return (false, false);
        }
    }

    /// <summary>
    /// What follows the claim, each step safe to take again: the meeting on the lead's timeline
    /// (its id is the booking's, so a second try finds it), the lead's pipeline once the meeting
    /// is confirmed, the owner told (once: the notification's key is the booking's), and last the
    /// booking marked done. A report that stops part-way leaves the booking not done, and the
    /// website's retry finishes it.
    /// </summary>
    /// <remarks>
    /// Not the request's token: the booking is claimed, and a website that stops waiting must not
    /// leave it half recorded.
    /// </remarks>
    private async Task CompleteAsync(Organization workspace, MeetingBooking booking, Lead lead, MeetingReportRequest report, string? site, bool created)
    {
        var ct = CancellationToken.None;
        var status = booking.Status;
        var off = status is MeetingBookingStatuses.Declined or MeetingBookingStatuses.Cancelled;
        var owner = await OwnerAsync(workspace, lead, ct);
        var name = NameOf(report, lead);
        var kind = KindOf(report.MeetingType);
        if (await _activities.GetByIdAsync(booking.Id, owner, workspace.Id, ct) == null)
        {
            await _activities.AddAsync(new Activity
            {
                Id = booking.Id,
                UserId = owner,
                OrganizationId = workspace.Id,
                Type = kind.ActivityType,
                // At the time it is asked for, so the calendar shows it there; the rule that an
                // activity is never ahead of now is for what people log by hand.
                OccurredAtUtc = booking.StartsAtUtc,
                DurationMinutes = booking.DurationMinutes,
                Outcome = off ? "cancelled" : null,
                Subject = Clip(Prefix(status) + Title(name, booking.Code, kind), 200),
                Body = Details(report, booking, site),
                Participants = Clip(string.IsNullOrWhiteSpace(report.Email) ? name : $"{name} <{report.Email.Trim()}>", 500),
                LeadId = lead.Id,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);
        }

        // A request is not a meeting yet: the pipeline waits for the team's answer.
        if (status is MeetingBookingStatuses.Booked or MeetingBookingStatuses.Cancelled)
            await RecordInPipelineAsync(workspace, lead.Id, owner, booking, cancelled: status == MeetingBookingStatuses.Cancelled, ct);
        // A phone call needs the number at hand: whoever takes it is told it with the booking.
        var call = kind == Phone && Blank(report.Phone) is { } phone ? $" · call {phone}" : "";
        var where = booking.Place == null ? "" : $" · {booking.Place}";
        var title = status switch
        {
            MeetingBookingStatuses.Requested => $"{kind.Noun} requested: {name}",
            MeetingBookingStatuses.Declined => $"{kind.Noun} request declined: {name}",
            MeetingBookingStatuses.Cancelled => $"{kind.Noun} cancelled: {name}",
            _ => $"{kind.Noun} booked: {name}",
        };
        await NotifyAsync(workspace, owner, lead.Id, booking, title,
            $"{When(booking)}{where}{call}{(status == MeetingBookingStatuses.Requested ? " · to approve or decline" : "")}{(booking.Code == null ? "" : $" · code {booking.Code}")}{(created ? " · a new lead" : "")}",
            ct);

        booking.ActivityId = booking.Id;
        booking.UpdatedAtUtc = DateTime.UtcNow;
        await _bookings.SaveAsync(ct);
    }

    private const string RequestedPrefix = "Requested: ";

    /// <summary>What the timeline's title starts with while a meeting is not, or no longer, a confirmed one.</summary>
    private static string Prefix(string status) => status switch
    {
        MeetingBookingStatuses.Requested => RequestedPrefix,
        MeetingBookingStatuses.Declined => "Declined: ",
        MeetingBookingStatuses.Cancelled => "Cancelled: ",
        _ => "",
    };

    /// <summary>
    /// A meeting moved on — a request approved or declined, a meeting cancelled: the booking
    /// first, then the timeline, the pipeline and the lead's owner, who is not told of an
    /// answer they gave themselves. <paramref name="decidedBy"/> is who answered here; null
    /// when the website reports it.
    /// </summary>
    /// <remarks>Not the request's token, as <see cref="CompleteAsync"/>: once the booking has moved, the rest follows.</remarks>
    private async Task MoveAsync(Organization workspace, MeetingBooking booking, string to, MeetingReportRequest? report, Guid? decidedBy)
    {
        var ct = CancellationToken.None;
        var now = DateTime.UtcNow;
        var answered = booking.Status == MeetingBookingStatuses.Requested && to is MeetingBookingStatuses.Booked or MeetingBookingStatuses.Declined;
        booking.Status = to;
        booking.UpdatedAtUtc = now;
        if (answered)
        {
            booking.DecidedAtUtc = now;
            booking.DecidedByUserId = decidedBy;
        }
        await _bookings.SaveAsync(ct);

        var lead = await _leads.GetByIdAsync(booking.LeadId, workspace.OwnerUserId, workspace.Id, ct);
        var name = report != null ? NameOf(report, lead) : lead == null ? "Someone" : LeadKindRules.PersonOf(lead).Name ?? lead.Name;
        Guid owner = lead == null ? workspace.OwnerUserId : await OwnerAsync(workspace, lead, ct);
        var kind = KindOf(booking.MeetingType ?? report?.MeetingType);
        var off = to is MeetingBookingStatuses.Declined or MeetingBookingStatuses.Cancelled;
        if (booking.ActivityId is Guid activityId
            && await _activities.GetByIdAsync(activityId, owner, workspace.Id, ct) is { } meeting)
        {
            var subject = meeting.Subject ?? Title(name, booking.Code, kind);
            if (subject.StartsWith(RequestedPrefix, StringComparison.Ordinal)) subject = subject[RequestedPrefix.Length..];
            if (off && !subject.StartsWith(Prefix(to), StringComparison.Ordinal)) subject = Prefix(to) + subject;
            meeting.Subject = Clip(subject, 200);
            meeting.Outcome = off ? "cancelled" : null;
            var on = now.ToString("d MMMM yyyy 'at' HH:mm 'UTC'", CultureInfo.InvariantCulture);
            var where = decidedBy == null ? "on the website" : "in Cadence";
            var line = to switch
            {
                MeetingBookingStatuses.Booked => $"Approved {where} on {on}: the meeting is confirmed, and the website has written to the person.",
                MeetingBookingStatuses.Declined => $"Declined {where} on {on}.",
                _ => $"Cancelled on the website on {on}.",
            };
            // Said once, should the answer given here and the website's report of it cross:
            // each step's line opens a paragraph with its own word.
            var opening = "\n\n" + line[..(line.IndexOf(' ') + 1)];
            meeting.Body = Answered(meeting.Body);
            if (meeting.Body?.Contains(opening, StringComparison.Ordinal) != true)
                meeting.Body = Clip($"{meeting.Body}\n\n{line}", 20_000);
            meeting.UpdatedAtUtc = now;
            await _activities.UpdateAsync(meeting, owner, workspace.Id, ct);
        }
        if (lead == null) return;

        if (to is MeetingBookingStatuses.Booked or MeetingBookingStatuses.Cancelled)
            await RecordInPipelineAsync(workspace, lead.Id, owner, booking, cancelled: to == MeetingBookingStatuses.Cancelled, ct);
        if (decidedBy == owner) return;
        var title = to switch
        {
            MeetingBookingStatuses.Booked => $"{kind.Noun} confirmed: {name}",
            MeetingBookingStatuses.Declined => $"{kind.Noun} request declined: {name}",
            _ => $"Meeting cancelled: {name}",
        };
        await NotifyAsync(workspace, owner, lead.Id, booking, title,
            $"{When(booking)}{(booking.Place == null ? "" : $" · {booking.Place}")}{(booking.Code == null ? "" : $" · code {booking.Code}")}", ct);
    }

    /// <summary>The lead named by its id, else the one with the email, else (for a request or a booking) a new one.</summary>
    private async Task<(Lead? Lead, bool Created)> LeadAsync(Organization workspace, MeetingReportRequest report, string? site, string status, CancellationToken ct)
    {
        var createIfNone = MeetingBookingStatuses.IsOpen(status);
        if (report.LeadId is Guid leadId && await _leads.GetByIdAsync(leadId, workspace.OwnerUserId, workspace.Id, ct) is { } byId)
            return (byId, false);
        var email = Blank(report.Email);
        if (email != null && await _bookings.LeadByEmailAsync(workspace.Id, email, ct) is { } byEmail)
            return (byEmail, false);
        if (!createIfNone || email == null) return (null, false);

        var starts = report.StartsAt!.Value;
        var created = await _leadService.CreateAsync(workspace.OwnerUserId, workspace.Id, new CreateLeadRequest
        {
            Name = Clip(NameOf(report, null), 200)!,
            Email = email,
            Phone = Clip(Blank(report.Phone), 50),
            // The language they booked in, on the website: what Cadence writes to them in.
            Language = AppLanguages.Normalise(report.Language),
            Status = "New",
            Source = Clip(site == null ? "Rendez-vous" : $"Rendez-vous {site}", 64),
            Description = Clip(Blank(report.Message), 2000),
            // A meeting already confirmed is its first step, and its status follows from it; a
            // request waits for the team's answer.
            PipelineState = status == MeetingBookingStatuses.Booked ? Pipeline(null, starts, cancelled: false) : null,
        }, ct);
        if (created.IsSuccess && await _leads.GetByIdAsync(created.Value.Id, workspace.OwnerUserId, workspace.Id, ct) is { } lead)
            return (lead, true);
        // Made a moment ago by a report sent twice at once: that lead, then.
        if (await _bookings.LeadByEmailAsync(workspace.Id, email, ct) is { } meanwhile) return (meanwhile, false);
        _logger.LogWarning("A meeting booked on the website could not make its lead: {Error}", created.IsFailure ? created.Error.Description : "not found after it was made");
        return (null, false);
    }

    /// <summary>The meeting in the lead's pipeline, so its sales tracker and status show it; a lead past that step is left as it is.</summary>
    private async Task RecordInPipelineAsync(Organization workspace, Guid leadId, Guid actor, MeetingBooking booking, bool cancelled, CancellationToken ct)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var lead = await _leads.GetByIdAsync(leadId, actor, workspace.Id, ct);
                if (lead == null) return;
                var state = Pipeline(lead.PipelineState, Starts(booking), cancelled);
                if (state == null || state == lead.PipelineState) return;
                lead.PipelineState = state;
                try
                {
                    await _statusSync.SaveAsync(lead, actor, workspace.Id, changedByUserId: null, ct);
                    return;
                }
                catch (ConcurrencyConflictException) when (attempt < 3)
                {
                    // Saved by someone else meanwhile: the steps go on the newer copy.
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The meeting is on the timeline; the pipeline is a summary of it.
            _logger.LogWarning(ex, "Meeting booking {BookingId}: lead {LeadId}'s pipeline could not be brought up to date", booking.BookingId, leadId);
        }
    }

    /// <summary>When it is, on the clock it was booked by.</summary>
    private static DateTimeOffset Starts(MeetingBooking booking) =>
        new DateTimeOffset(DateTime.SpecifyKind(booking.StartsAtUtc, DateTimeKind.Utc)).ToOffset(TimeSpan.FromMinutes(booking.OffsetMinutes));

    /// <summary>
    /// The lead's pipeline with the meeting in it (contacted, meeting scheduled, on its day), or
    /// without it once cancelled; null when the lead is past the meeting step, or the pipeline
    /// cannot be read, and is left as it is.
    /// </summary>
    public static string? Pipeline(string? current, DateTimeOffset starts, bool cancelled)
    {
        JsonObject state;
        try
        {
            state = string.IsNullOrWhiteSpace(current) ? new JsonObject() : JsonNode.Parse(current)?.AsObject() ?? new JsonObject();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
        // Met already, or on to the contract: this booking is another meeting, which the timeline holds.
        if (state["meetingAttended"] is JsonValue || state["contractStatus"] is JsonValue) return null;
        var day = starts.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (cancelled)
        {
            if (state["meetingDate"]?.GetValueKind() != JsonValueKind.String || state["meetingDate"]!.GetValue<string>() != day) return null;
            state.Remove("meetingDate");
            state["contactOutcome"] = "follow_up";
            return state.ToJsonString();
        }
        state["outreachStatus"] = "contacted";
        if (state["outreachDate"] is not JsonValue) state["outreachDate"] = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        state["contactOutcome"] = "meeting_scheduled";
        state["meetingDate"] = day;
        return state.ToJsonString();
    }

    /// <summary>The lead's owner while they are in the workspace, else whoever made it, else the workspace's owner.</summary>
    private async Task<Guid> OwnerAsync(Organization workspace, Lead lead, CancellationToken ct)
    {
        foreach (var candidate in new[] { lead.AssignedToUserId, (Guid?)lead.UserId })
            if (candidate is Guid id && await _organizations.GetMemberRoleAsync(id, workspace.Id, ct) != null) return id;
        return workspace.OwnerUserId;
    }

    private async Task NotifyAsync(Organization workspace, Guid owner, Guid leadId, MeetingBooking booking, string title, string message, CancellationToken ct)
    {
        try
        {
            var key = $"meeting:{booking.Id:N}:{booking.Status}";
            // Told once: a retry that finishes a report finds the first one's notification.
            if ((await _sentNotifications.GetExistingSourceKeysAsync(owner, [key], ct)).Count > 0) return;
            await _notifications.CreateAsync(owner, workspace.Id, new CreateNotificationRequest(
                "lead", Clip(title, 200)!, Clip(message, 1000), $"/leads/{leadId}", SourceKey: key), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Meeting booking {BookingId}: the lead's owner could not be told", booking.BookingId);
        }
    }

    private static Error? Problem(MeetingReportRequest r)
    {
        var bookingId = r.BookingId?.Trim() ?? "";
        if (bookingId.Length == 0 || bookingId.Length > 100) return new Error("Meeting.BookingId", "bookingId is required, at most 100 characters.");
        var status = r.Status?.Trim().ToLowerInvariant();
        if (status is not (MeetingBookingStatuses.Requested or MeetingBookingStatuses.Booked or MeetingBookingStatuses.Declined or MeetingBookingStatuses.Cancelled))
            return new Error("Meeting.Status", "status is \"requested\", \"booked\", \"declined\" or \"cancelled\".");
        if (r.StartsAt is not DateTimeOffset starts || starts.Year < 2000 || starts.Year > 2100)
            return new Error("Meeting.StartsAt", "startsAt is the meeting's start, in ISO 8601 with its offset.");
        if (r.DurationMinutes is int minutes && (minutes < 0 || minutes > ActivityFacts.MaxDurationMinutes))
            return new Error("Meeting.Duration", "durationMinutes is between 0 and 1440.");
        if (Blank(r.Email) is { } email && !ValidationHelper.IsValidEmail(email))
            return new Error("Meeting.Email", "email is not an email address.");
        if ((r.Message?.Length ?? 0) > 4000) return new Error("Meeting.Message", "message is at most 4000 characters.");
        if (Blank(r.MeetingType) != null && KindOf(r.MeetingType) == Unknown)
            return new Error("Meeting.Type", "meetingType is \"video\", \"address\", \"hotel\", \"in_person\" or \"phone\".");
        if (r.LeadId == null && Blank(r.Email) == null)
            return new Error("Meeting.Who", "leadId or email is required.");
        return null;
    }

    /// <summary>The booking page's site, as people say it: "pavillon46.ch".</summary>
    private static string? Site(string? bookingPage)
    {
        if (!Uri.TryCreate(bookingPage?.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;
        var host = uri.Host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    private static string NameOf(MeetingReportRequest r, Lead? lead)
    {
        var given = string.Join(' ', new[] { Blank(r.FirstName), Blank(r.LastName) }.Where(p => p != null));
        if (given.Length > 0) return given;
        if (lead != null) return LeadKindRules.PersonOf(lead).Name ?? lead.Name;
        var email = Blank(r.Email) ?? "";
        var at = email.IndexOf('@');
        return at > 0 ? email[..at] : "Someone";
    }

    private static string Title(string name, string? code, MeetingKind? kind = null)
    {
        var noun = (kind ?? InPerson).Noun;
        return code == null ? $"{noun} with {name}" : $"{noun} with {name} ({code})";
    }

    /// <summary>How a meeting is held: the website's word for it, the timeline's type, what it is called, and how the details say it.</summary>
    private sealed record MeetingKind(string Key, string ActivityType, string Noun, string How);

    private static readonly MeetingKind InPerson = new("in_person", "meeting", "Meeting", "In person, at the club");
    private static readonly MeetingKind Video = new("video", "video", "Video call", "Video call");
    // A meeting on the timeline, not a "call": a booked call has its time, and the calendar
    // shows meetings and video calls (a call logged by hand is one already made).
    private static readonly MeetingKind Phone = new("phone", "meeting", "Phone call", "Phone call");
    // Somewhere the person chose and named: the details say where.
    private static readonly MeetingKind Address = new("address", "meeting", "Meeting", "At an address of their choosing");
    private static readonly MeetingKind Hotel = new("hotel", "meeting", "Meeting", "At a hotel");
    private static readonly MeetingKind Unknown = new("", "meeting", "Meeting", "");

    /// <summary>
    /// The way of meeting the website reports, in the words a website may use for it ("visio",
    /// "call"); none given: in person, as before the website offered a choice.
    /// </summary>
    private static MeetingKind KindOf(string? meetingType) =>
        (Blank(meetingType)?.ToLowerInvariant().Replace('-', '_').Replace(' ', '_')) switch
        {
            null or "in_person" or "inperson" or "at_the_club" or "club" => InPerson,
            "video" or "video_call" or "visio" or "videocall" => Video,
            "phone" or "phone_call" or "call" or "telephone" => Phone,
            "address" or "their_address" or "own_address" or "place" => Address,
            "hotel" or "at_a_hotel" => Hotel,
            _ => Unknown,
        };

    /// <summary>"Thursday 3 December 2026, 14:30–15:15 (UTC+01:00)": as the person booked it.</summary>
    private static string When(MeetingBooking b)
    {
        var start = Starts(b);
        var offset = start.Offset;
        var text = start.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        if (b.DurationMinutes is int minutes && minutes > 0) text += "–" + start.AddMinutes(minutes).ToString("HH:mm", CultureInfo.InvariantCulture);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return $"{text} (UTC{sign}{offset.Duration():hh\\:mm})";
    }

    private static string Details(MeetingReportRequest r, MeetingBooking b, string? site)
    {
        var on = site ?? "the website";
        var lines = new List<string?>
        {
            b.Status switch
            {
                MeetingBookingStatuses.Requested => $"Requested on {on}.{Waits}",
                MeetingBookingStatuses.Declined => $"Requested on {on}, and declined.",
                MeetingBookingStatuses.Cancelled => $"Booked and then cancelled on {on}.",
                _ => $"Booked on {on}.",
            },
            $"When: {When(b)}",
            $"How: {KindOf(r.MeetingType).How}",
            b.Place == null ? null : $"Where: {b.Place}",
            b.Code == null ? null : $"Booking code: {b.Code}",
            Blank(r.Email) is { } email ? $"Email: {email}" : null,
            Blank(r.Phone) is { } phone ? $"Phone: {phone}" : null,
            Blank(r.Language) is { } language ? $"Language: {(language.StartsWith("fr", StringComparison.OrdinalIgnoreCase) ? "French" : language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "English" : language)}" : null,
            Blank(r.Message) is { } message ? $"Message:\n{message}" : null,
            $"Booking reference: {b.BookingId}",
        };
        return Clip(string.Join("\n", lines.Where(l => l != null)), 20_000)!;
    }

    private const string Waits = " It waits for an answer: approve or decline it on the lead.";

    /// <summary>These <see cref="Details"/> once the request is answered or cancelled: it waits no more.</summary>
    public static string? Answered(string? details) => details?.Replace(Waits, "", StringComparison.Ordinal);

    /// <summary>What the person wrote, out of these <see cref="Details"/> or the beginning of them; empty when they wrote nothing.</summary>
    public static string MessageIn(string? details, string bookingId) =>
        Regex.Match(details ?? "", $@"\nMessage:\n(.*?)(?:\nBooking reference: {Regex.Escape(bookingId)}|\z)", RegexOptions.Singleline).Groups[1].Value;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? Clip(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];
}
