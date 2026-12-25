using System.Globalization;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantNews"/>
/// <remarks>
/// Read from the records themselves, each as its page shows it to this person: somebody else's private deal is
/// neither told nor counted. Who made a lead, closed a deal or handed something over is read from the history.
/// </remarks>
public sealed class AssistantNews : IAssistantNews
{
    private const int DaysBack = 31;

    /// <summary>
    /// The sorts of news, in the order they are told, and what each is counted under. A record is told once,
    /// by its first sort here, so that an answered request is not told as one still waiting.
    /// </summary>
    private static readonly (string What, string Count)[] Sorts =
    [
        ("meeting_answered", "meetings_answered"), ("meeting_asked", "meetings_asked"), ("customer_wrote", "customers_wrote"), ("task_given", "tasks_given"),
        ("deal_won", "deals_won"), ("deal_lost", "deals_lost"), ("deal_given", "deals_given"), ("lead_given", "leads_given"),
        ("application_decided", "applications_decided"), ("new_application", "new_applications"), ("renewal_decided", "renewals_decided"),
        ("new_lead", "new_leads"), ("deal_moved", "deals_moved"), ("new_deal", "new_deals"),
        ("booking_cancelled", "bookings_cancelled"), ("new_booking", "new_bookings"), ("event_signup", "event_signups"),
    ];

    private readonly AppDbContext _db;

    public AssistantNews(AppDbContext db) => _db = db;

    /// <summary>One piece of news as it is read; which of the last fields it has depends on its sort.</summary>
    private sealed class Row
    {
        public Guid Id { get; init; }
        public DateTime? When { get; init; }
        public string Title { get; init; } = "";
        public Guid? By { get; init; }
        public string? ByName { get; init; }
        public bool Outside { get; init; }

        public bool Mine { get; init; }
        public string? Text { get; init; }
        public string? State { get; init; }
        public decimal? Amount { get; init; }
        public string? Currency { get; init; }
        public DateTime? Starts { get; init; }
        public DateTime? Ends { get; init; }
        public int People { get; init; }
        public int Waiting { get; init; }
    }

    /// <summary>One person's question, and the news gathered for it.</summary>
    private sealed record Gathering(Guid OrganizationId, Guid UserId, DateTime Since, int Most, TimeZoneInfo Zone, string Currency, CancellationToken Ct)
    {
        public Dictionary<string, int> Counts { get; } = new();
        public List<(string What, string Kind, Row Row, string? Detail)> Items { get; } = new();

        /// <param name="counted">How many there were, when that is not the number of <paramref name="rows"/>.</param>
        public async Task AddAsync(string what, string kind, IQueryable<Row> rows, Func<Row, string?> detail, int? counted = null)
        {
            rows = rows.Where(r => r.When >= Since);
            var count = counted ?? await rows.CountAsync(Ct);
            if (count == 0) return;
            Counts[Sorts.First(s => s.What == what).Count] = count;
            // What this person did they know.
            var others = await rows.Where(r => r.By != UserId).OrderByDescending(r => r.When).ThenBy(r => r.Id).Take(Most).ToListAsync(Ct);
            Items.AddRange(others.Select(r => (what, kind, r, detail(r))));
        }

        public string At(DateTime? utc, string format = "ddd d MMM, HH:mm") =>
            TimeZoneInfo.ConvertTimeFromUtc(utc!.Value, Zone).ToString(format, CultureInfo.InvariantCulture);

        public string? Money(Row r) => r.Amount is decimal amount
            ? $"{(RegionalSettings.TryCurrency(r.Currency, out var code) ? code : Currency)} {amount.ToString("#,##0.##", CultureInfo.InvariantCulture)}" : null;
    }

    public async Task<Result<NewsAnswer>> SinceAsync(Guid organizationId, Guid userId, NewsQuestion question, CancellationToken ct = default)
    {
        var org = await _db.Organizations.Where(o => o.Id == organizationId)
            .Select(o => new { o.Currency, o.TimeZone, o.SalesModuleOff, o.ClubModuleOff }).FirstAsync(ct);
        var zone = RegionalSettings.ZoneOf(org.TimeZone);
        if (question.Since == null) return DomainErrors.AssistantLook.Invalid("Say \"since\" when: a day, as 2026-12-27, or a moment, as 2026-12-27T18:00:00Z.");
        if (LookInput.Moment("since", question.Since, zone, out var start) is { } wrong) return wrong;
        var now = DateTime.UtcNow;
        if (start > now) return DomainErrors.AssistantLook.Invalid("\"since\" is still to come.");
        if (start < RegionalSettings.StartOfDayUtc(RegionalSettings.TodayIn(zone, now).AddDays(-DaysBack), zone))
            return DomainErrors.AssistantLook.Invalid($"\"since\" is at most {DaysBack} days back.");

        var size = Math.Clamp(question.Take ?? 40, 1, 100);
        var news = new Gathering(organizationId, userId, start, Math.Max(5, size / 4), zone, org.Currency, ct);
        await WorkAsync(news, !org.SalesModuleOff);
        if (!org.SalesModuleOff) await SalesAsync(news);
        if (!org.ClubModuleOff) await ClubAsync(news);

        var told = news.Items.OrderBy(i => Array.FindIndex(Sorts, s => s.What == i.What)).DistinctBy(i => (i.Kind, i.Row.Id)).Take(size).ToList();
        var ids = told.Select(i => i.Row.By).OfType<Guid>().Distinct().ToList();
        var names = await _db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        return new NewsAnswer(start, news.Counts, told.Select(i => new NewsItem(
            i.Row.When!.Value, i.What, i.Kind, i.Row.Id, i.Row.Title, string.IsNullOrWhiteSpace(i.Detail) ? null : i.Detail,
            i.Row.ByName ?? (i.Row.By is Guid by ? names.GetValueOrDefault(by) : null), i.Row.Outside)).ToList());
    }

    private IQueryable<AuditEvent> History(Gathering news, string type, string action) =>
        _db.AuditEvents.Where(a => a.OrganizationId == news.OrganizationId && a.EntityType == type && a.Action == action);

    /// <summary>
    /// This person's records by who handed them over last, and when. One that nobody handed over keeps the
    /// maker and the moment it came with.
    /// </summary>
    private IQueryable<Row> Given(Gathering news, string type, IQueryable<Row> records)
    {
        var given = History(news, type, "assigned");
        return from r in records
               where r.Mine
               let line = given.Where(a => a.EntityId == r.Id).OrderByDescending(a => a.CreatedAtUtc).FirstOrDefault()
               select new Row
               {
                   Id = r.Id, Title = r.Title, Outside = r.Outside, Text = r.Text, Starts = r.Starts,
                   When = line != null ? line.CreatedAtUtc : r.When,
                   By = line != null ? line.ActorUserId : r.By,
               };
    }

    // ── what belongs to both modules ─────────────────────────────────────────

    private async Task WorkAsync(Gathering news, bool sales)
    {
        await news.AddAsync("customer_wrote", "email",
            from mail in _db.InboundEmails
            join entry in _db.Activities.VisibleTo(_db, news.UserId, news.OrganizationId) on mail.ActivityId equals (Guid?)entry.Id
            where mail.OrganizationId == news.OrganizationId && (sales || (entry.LeadId == null && entry.DealId == null))
                // An out-of-office is no answer: the message it came to stays unanswered.
                && _db.OutboundMessages.Any(m => m.Id == mail.OutboundMessageId && m.RepliedAtUtc <= mail.ReceivedAtUtc)
            select new Row
            {
                Id = entry.Id, When = mail.ReceivedAtUtc, By = null, Outside = true, Text = mail.Subject,
                Title = entry.Lead != null ? entry.Lead.Name : entry.Contact != null ? entry.Contact.Name : mail.FromAddress,
            },
            r => r.Text);

        await news.AddAsync("task_given", "task",
            Given(news, "task", _db.TaskItems.VisibleTo(_db, news.UserId, news.OrganizationId)
                .Where(t => !t.Completed && t.Status != TaskStatus.Completed && t.Status != TaskStatus.Cancelled)
                .Select(t => new Row
                {
                    Id = t.Id, When = t.CreatedAtUtc, By = t.UserId, Title = t.Title, Mine = t.AssigneeId == news.UserId, Outside = false, Text = null, Starts = t.DueDateUtc,
                })),
            r => r.Starts == null ? null : $"due {news.At(r.Starts, "ddd d MMM")}");
    }

    // ── Sales ────────────────────────────────────────────────────────────────

    private async Task SalesAsync(Gathering news)
    {
        var made = History(news, "lead", "created");
        var leads = _db.Leads.Where(l => l.OrganizationId == news.OrganizationId).Select(l => new Row
        {
            Id = l.Id, When = l.CreatedAtUtc, Title = l.Name, Mine = l.AssignedToUserId == news.UserId, Text = l.Source, Starts = null,
            By = made.Where(a => a.EntityId == l.Id).Select(a => a.ActorUserId).FirstOrDefault(),
            Outside = !made.Any(a => a.EntityId == l.Id && a.ActorUserId != null),
        });
        await news.AddAsync("lead_given", "lead", Given(news, "lead", leads), r => r.Text);
        await news.AddAsync("new_lead", "lead", leads, r => r.Text);

        // A meeting asked for on the website, and what became of it.
        var meetings = from m in _db.MeetingBookings
                       join l in _db.Leads on m.LeadId equals l.Id
                       where m.OrganizationId == news.OrganizationId
                       select new Row
                       {
                           Id = m.Id, When = m.CreatedAtUtc, By = null, Title = l.Name, Outside = true, State = m.Status, Starts = m.StartsAtUtc,
                       };
        string Meeting(Row r) => $"{news.At(r.Starts)}, {(r.State == MeetingBookingStatuses.Requested ? "waiting for an answer" : r.State == MeetingBookingStatuses.Booked ? "confirmed" : r.State)}";
        await news.AddAsync("meeting_asked", "meeting", meetings, Meeting);
        await news.AddAsync("meeting_answered", "meeting",
            from m in _db.MeetingBookings
            join l in _db.Leads on m.LeadId equals l.Id
            where m.OrganizationId == news.OrganizationId && (m.DecidedAtUtc != null || m.Status == MeetingBookingStatuses.Cancelled)
            select new Row
            {
                Id = m.Id, Title = l.Name, Outside = true, State = m.Status, Starts = m.StartsAtUtc,
                When = m.Status == MeetingBookingStatuses.Cancelled ? m.UpdatedAtUtc : m.DecidedAtUtc,
                By = m.Status == MeetingBookingStatuses.Cancelled ? null : m.DecidedByUserId,
            }, Meeting);

        var deals = _db.Deals.VisibleTo(_db, news.UserId, news.OrganizationId);
        var all = deals.Select(d => new Row
        {
            Id = d.Id, When = d.CreatedAtUtc, By = d.UserId, Title = d.Name, Mine = d.AssigneeId == news.UserId, Outside = false, Text = null, Starts = null,
            Amount = d.Amount, Currency = d.Currency,
        });
        await news.AddAsync("deal_given", "deal", Given(news, "deal", all), _ => null);
        await news.AddAsync("new_deal", "deal", all, news.Money);
        var moved = History(news, "deal", "status_changed");
        IQueryable<Row> Closed(bool won) => deals.Where(d => d.IsWon == won).Select(d => new Row
        {
            Id = d.Id, When = d.ClosedAtUtc, Title = d.Name, Amount = d.Amount, Currency = d.Currency, Text = d.ClosedReason,
            By = moved.Where(a => a.EntityId == d.Id).OrderByDescending(a => a.CreatedAtUtc).Select(a => a.ActorUserId).FirstOrDefault(),
        });
        await news.AddAsync("deal_won", "deal", Closed(true), news.Money);
        await news.AddAsync("deal_lost", "deal", Closed(false), r => string.Join(", ", new[] { news.Money(r), r.Text }.Where(t => !string.IsNullOrWhiteSpace(t))));
        await news.AddAsync("deal_moved", "deal",
            from move in _db.DealStageChanges
            join d in deals on move.DealId equals d.Id
            // Each deal's latest move. The first is where it was made, and one that is closed was won or lost.
            where d.IsWon == null && move.FromStageName != null && !_db.DealStageChanges.Any(later => later.DealId == move.DealId && later.ChangedAtUtc > move.ChangedAtUtc)
            select new Row { Id = d.Id, When = move.ChangedAtUtc, By = move.ChangedByUserId, Title = d.Name, State = move.FromStageName, Text = move.ToStageName },
            r => $"from {r.State} to {r.Text}");
    }

    // ── Club ─────────────────────────────────────────────────────────────────

    private async Task ClubAsync(Gathering news)
    {
        var applications = _db.ClubApplications.Where(a => a.OrganizationId == news.OrganizationId);
        string Application(Row r) => $"{r.Text}, {LookInput.Plain(r.State!).ToLowerInvariant()}";
        await news.AddAsync("new_application", "applicant",
            applications.Select(a => new Row
            {
                Id = a.Id, When = a.SubmittedAtUtc, By = null, Title = a.FirstName + " " + a.LastName, Text = a.RequestedTier, State = a.Status,
                Outside = a.Source == ApplicationSources.PublicForm,
            }), Application);
        await news.AddAsync("application_decided", "applicant",
            applications.Where(a => a.Status == ApplicationStatuses.Approved || a.Status == ApplicationStatuses.Rejected || a.Status == ApplicationStatuses.Waitlisted).Select(a => new Row
            {
                Id = a.Id, When = a.ApprovedAtUtc ?? a.ReviewedAtUtc, By = a.ApprovedByUserId ?? a.ReviewedByUserId,
                Title = a.FirstName + " " + a.LastName, Text = a.RequestedTier, State = a.Status,
                Outside = a.Source == ApplicationSources.PublicForm,
            }), Application);
        await news.AddAsync("renewal_decided", "member",
            from r in _db.ClubRenewals
            join m in _db.ClubMembers on r.MemberId equals m.Id
            where r.OrganizationId == news.OrganizationId && m.ErasedAtUtc == null && (r.Stage == RenewalStages.Renewed || r.Stage == RenewalStages.Lapsed)
            select new Row
            {
                Id = m.Id, When = r.StageSetAtUtc, By = r.StageSetByUserId, ByName = r.StageSetByName,
                Title = m.FirstName + " " + m.LastName, State = r.Stage, Ends = r.RenewedUntilUtc,
            },
            r => r.State == RenewalStages.Lapsed ? "will not renew" : r.Ends == null ? "renewed" : $"renewed until {news.At(r.Ends, "d MMM yyyy")}");

        // Who cancelled is kept by name only, with a mark behind it when it was done through Claude.
        var me = await _db.Users.Where(u => u.Id == news.UserId).Select(u => u.Name).FirstAsync(news.Ct);
        // A private event's hold on a space is no booking anybody made.
        var bookings = _db.ClubReservations.Where(b => b.OrganizationId == news.OrganizationId && b.PrivateEventId == null);
        string Booking(Row r) =>
            $"{r.Text}, {news.At(r.Starts)} to {news.At(r.Ends, "HH:mm")}, {r.People} {(r.People == 1 ? "person" : "people")}{(r.State == ReservationStatuses.Cancelled ? ", cancelled" : "")}";
        await news.AddAsync("new_booking", "booking",
            bookings.Select(b => new Row
            {
                Id = b.Id, When = b.CreatedAtUtc, By = b.CreatedByUserId, ByName = b.CreatedByName, Title = b.MemberName,
                Text = b.ResourceName, State = b.Status, Starts = b.StartAtUtc, Ends = b.EndAtUtc, People = b.PartySize,
            }), Booking);
        await news.AddAsync("booking_cancelled", "booking",
            bookings.Select(b => new Row
            {
                Id = b.Id, When = b.CancelledAtUtc, By = b.CancelledByName == me || b.CancelledByName == me + " (Claude)" ? news.UserId : null,
                ByName = b.CancelledByName, Title = b.MemberName,
                Text = b.ResourceName, State = b.Status, Starts = b.StartAtUtc, Ends = b.EndAtUtc, People = b.PartySize,
            }), Booking);

        // An event is told once, with how many signed up, and counted by the sign-ups.
        var signups = _db.ClubEventRegistrations.Where(r => r.OrganizationId == news.OrganizationId && r.RegisteredAtUtc >= news.Since && r.Status != RegistrationStatuses.Cancelled);
        await news.AddAsync("event_signup", "event",
            from s in signups.Where(r => r.CreatedByUserId != news.UserId).GroupBy(r => r.EventId)
                .Select(g => new { EventId = g.Key, Last = g.Max(r => r.RegisteredAtUtc), People = g.Count(), Waiting = g.Count(r => r.Status == RegistrationStatuses.Waitlisted) })
            join e in _db.ClubEvents on s.EventId equals e.Id
            select new Row { Id = e.Id, When = s.Last, By = null, Title = e.Name, Starts = e.StartAtUtc, People = s.People, Waiting = s.Waiting },
            r => $"{r.People} signed up for {news.At(r.Starts)}{(r.Waiting == 0 ? "" : $", {r.Waiting} of them on the waiting list")}",
            await signups.CountAsync(news.Ct));
    }
}
