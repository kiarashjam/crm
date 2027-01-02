using System.Globalization;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Services.Retention;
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
    private const int FirstLetters = 300; // of what somebody wrote
    private const int OfTheRest = 8;
    private const int OfTheirOwn = 5; // of each sort

    /// <summary>What the news is about, in the order it is told.</summary>
    private enum Part { ForThem, Done, People, Rest }

    /// <summary>
    /// The sorts of news, and what each is counted under. A record is told once, by its first sort here,
    /// so that an answered request is not told as one still waiting.
    /// </summary>
    private static readonly (string What, string Count, Part Part)[] Sorts =
    [
        ("task_comment", "task_comments", Part.ForThem), ("mention", "mentions", Part.ForThem), ("customer_wrote", "customers_wrote", Part.ForThem),
        ("meeting_answered", "meetings_answered", Part.Done), ("meeting_asked", "meetings_asked", Part.ForThem), ("task_given", "tasks_given", Part.ForThem),
        ("deal_won", "deals_won", Part.Done), ("deal_lost", "deals_lost", Part.Done), ("deal_given", "deals_given", Part.ForThem), ("lead_given", "leads_given", Part.ForThem),
        ("application_decided", "applications_decided", Part.Done), ("member_not_renewing", "members_not_renewing", Part.Done), ("membership_renewed", "memberships_renewed", Part.Done),
        ("deal_moved", "deals_moved", Part.Done),
        ("new_application", "new_applications", Part.People), ("new_member", "new_members", Part.People), ("event_signup", "event_signups", Part.People),
        ("new_lead", "new_leads", Part.Rest), ("new_deal", "new_deals", Part.Rest), ("booking_cancelled", "bookings_cancelled", Part.Rest), ("new_booking", "new_bookings", Part.Rest),
    ];

    /// <summary>What this person did themselves and may want to go back to, in the order it is told. The rest of it is only counted.</summary>
    private static readonly string[] OwnSorts = ["application_decided", "member_not_renewing", "membership_renewed", "deal_won", "deal_lost", "booking_cancelled"];

    private readonly AppDbContext _db;

    public AssistantNews(AppDbContext db) => _db = db;

    /// <summary>One piece of news as it is read; which of the last fields it has depends on its sort.</summary>
    private sealed class Row
    {
        public Guid Id { get; init; }
        /// <summary>For what one record can have several of: which one.</summary>
        public Guid? Of { get; init; }
        public DateTime? When { get; init; }
        public string Title { get; init; } = "";
        public string? Wrote { get; init; }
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
    private sealed record Gathering(Guid OrganizationId, Guid UserId, DateTime Since, DateTime Until, int Most, TimeZoneInfo Zone, string Currency, CancellationToken Ct)
    {
        public Dictionary<string, int> Counts { get; } = new();
        public Dictionary<string, int> Mine { get; } = new();
        public List<(string What, string Kind, Row Row, string? Detail)> Items { get; } = new();

        /// <summary>What this person did, of the <see cref="OwnSorts"/>.</summary>
        public List<(string What, string Kind, Row Row, string? Detail)> Own { get; } = new();

        /// <param name="counted">How many there were and how many of them this person's, when that is not the number of <paramref name="rows"/>.</param>
        public async Task AddAsync(string what, string kind, IQueryable<Row> rows, Func<Row, string?> detail, (int All, int Mine)? counted = null)
        {
            rows = rows.Where(r => r.When >= Since && r.When < Until);
            var (count, mine) = counted ?? (await rows.CountAsync(Ct), await rows.CountAsync(r => r.By == UserId, Ct));
            if (count == 0) return;
            var word = Sorts.First(s => s.What == what).Count;
            Counts[word] = Counts.GetValueOrDefault(word) + count;
            if (mine > 0) Mine[word] = mine;
            async Task TellAsync(List<(string, string, Row, string?)> to, IQueryable<Row> of, int most) =>
                to.AddRange((await of.OrderByDescending(r => r.When).ThenBy(r => r.Id).Take(most).ToListAsync(Ct)).Select(r => (what, kind, r, detail(r))));
            // What this person did they know.
            await TellAsync(Items, rows.Where(r => r.By != UserId), Most);
            if (mine > 0 && OwnSorts.Contains(what)) await TellAsync(Own, rows.Where(r => r.By == UserId), OfTheirOwn);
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
        var end = DateTime.MaxValue;
        if (question.Until != null && LookInput.Moment("until", question.Until, zone, out end) is { } wrongEnd) return wrongEnd;
        if (end <= start) return DomainErrors.AssistantLook.Invalid("The period ends before it starts.");

        var size = Math.Clamp(question.Take ?? 40, 1, 100);
        var news = new Gathering(organizationId, userId, start, end, Math.Max(5, size / 4), zone, org.Currency, ct);
        await WorkAsync(news, !org.SalesModuleOff);
        if (!org.SalesModuleOff) await SalesAsync(news);
        if (!org.ClubModuleOff) await ClubAsync(news);

        var once = news.Items.OrderBy(i => Array.FindIndex(Sorts, s => s.What == i.What)).DistinctBy(i => (i.Kind, i.Row.Id, i.Row.Of)).ToLookup(i => Sorts.First(s => s.What == i.What).Part);
        // Of the rest a few of each sort: two hundred new leads are a number, not news.
        var few = once[Part.Rest].GroupBy(i => i.What).SelectMany(sort => sort.Select((item, place) => (item, place))).OrderBy(i => i.place).Take(OfTheRest).Select(i => i.item);
        var told = new[] { once[Part.ForThem], once[Part.Done], once[Part.People], few }.SelectMany(part => part.OrderByDescending(i => i.Row.When)).Take(size).ToList();
        var own = news.Own.OrderBy(i => Array.IndexOf(OwnSorts, i.What)).DistinctBy(i => (i.Kind, i.Row.Id)).ToList();
        var ids = told.Concat(own).Select(i => i.Row.By).OfType<Guid>().Distinct().ToList();
        var names = await _db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        List<NewsItem> Lines(IEnumerable<(string What, string Kind, Row Row, string? Detail)> of) => of.Select(i => new NewsItem(
            i.Row.When!.Value, i.What, i.Kind, i.Row.Id, i.Row.Title, string.IsNullOrWhiteSpace(i.Detail) ? null : i.Detail,
            i.Row.ByName ?? (i.Row.By is Guid by ? names.GetValueOrDefault(by) : null), i.Row.Outside, LookText.Clip(i.Row.Wrote, FirstLetters))).ToList();
        return new NewsAnswer(start, question.Until == null ? null : end, news.Counts, news.Mine.Count == 0 ? null : news.Mine, Lines(told)) { Own = own.Count == 0 ? null : Lines(own) };
    }

    private IQueryable<AuditEvent> History(Gathering news, string type, string action) =>
        _db.AuditEvents.Where(a => a.OrganizationId == news.OrganizationId && a.EntityType == type && a.Action == action && a.CreatedAtUtc < news.Until);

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
                Id = entry.Id, When = mail.ReceivedAtUtc, By = null, Outside = true, Text = mail.Subject, Wrote = entry.Body,
                Title = entry.Lead != null ? entry.Lead.Name : entry.Contact != null ? entry.Contact.Name : mail.FromAddress,
                Mine = entry.UserId == news.UserId, State = entry.User.Name,
            },
            r => LookText.Join(", ", r.Text, r.Mine ? null : $"an answer to {r.State}"));

        var tasks = _db.TaskItems.VisibleTo(_db, news.UserId, news.OrganizationId);
        await TellThemAsync(news, tasks);
        await news.AddAsync("task_given", "task",
            Given(news, "task", tasks
                .Where(t => !t.Completed && t.Status != TaskStatus.Completed && t.Status != TaskStatus.Cancelled)
                .Select(t => new Row
                {
                    Id = t.Id, When = t.CreatedAtUtc, By = t.UserId, Title = t.Title, Mine = t.AssigneeId == news.UserId, Outside = false, Text = null, Starts = t.DueDateUtc,
                })),
            r => r.Starts == null ? null : $"due {news.At(r.Starts, "ddd d MMM")}");
    }

    /// <summary>What colleagues wrote for this person: comments on the tasks they work or made, and whatever names them as "@Anna". It is what their bell rings for.</summary>
    private async Task TellThemAsync(Gathering news, IQueryable<TaskItem> tasks)
    {
        var people = await _db.OrganizationMembers.Where(m => m.OrganizationId == news.OrganizationId).Select(m => new Mentions.Person(m.UserId, m.User.Name, m.User.Email)).ToListAsync(news.Ct);
        var called = "@" + (people.FirstOrDefault(p => p.UserId == news.UserId)?.Name ?? "").Split(' ')[0];
        List<Guid> Naming(IEnumerable<(Guid Id, string? Text)> texts) => texts.Where(t => Mentions.Find(t.Text, people).Contains(news.UserId)).Select(t => t.Id).ToList();

        var comments = from c in _db.TaskComments
                       join t in tasks on c.TaskItemId equals t.Id
                       select new { c.Id, c.Body, c.AuthorId, c.CreatedAtUtc, Task = t.Id, t.Title, Mine = t.AssigneeId == news.UserId || t.UserId == news.UserId };
        var naming = Naming((await comments.Where(c => !c.Mine && c.CreatedAtUtc >= news.Since && c.CreatedAtUtc < news.Until && c.Body.Contains(called)).Select(c => new { c.Id, c.Body }).ToListAsync(news.Ct))
            .Select(c => (c.Id, (string?)c.Body)));
        await news.AddAsync("task_comment", "task",
            comments.Where(c => c.Mine || naming.Contains(c.Id)).Select(c => new Row { Id = c.Task, Of = c.Id, When = c.CreatedAtUtc, By = c.AuthorId, Title = c.Title, Wrote = c.Body }), _ => null);

        // A meeting asked for on the website stands under the name of whoever has the lead, with the words that a stranger typed there: it is told as asked for, and never as what a colleague wrote.
        var entries = _db.Activities.VisibleTo(_db, news.UserId, news.OrganizationId)
            .Where(a => a.UserId != news.UserId && a.Type != "system" && a.Direction != ActivityFacts.Inbound && !_db.MeetingBookings.Any(m => m.Id == a.Id));
        var named = Naming((await entries.Where(a => a.CreatedAtUtc >= news.Since && a.CreatedAtUtc < news.Until && (a.Body!.Contains(called) || a.Subject!.Contains(called)))
            .Select(a => new { a.Id, a.Subject, a.Body }).ToListAsync(news.Ct)).Select(a => (a.Id, (string?)Mentions.TextOf(a.Subject, a.Body))));
        if (named.Count == 0) return;
        foreach (var sort in (await entries.Where(a => named.Contains(a.Id)).Select(a => a.Type).Distinct().ToListAsync(news.Ct)).GroupBy(t => LookKinds.OfActivity(t)!))
            await news.AddAsync("mention", sort.Key, entries.Where(a => named.Contains(a.Id) && sort.Contains(a.Type)).Select(a => new Row
            {
                Id = a.Id, When = a.CreatedAtUtc, By = a.UserId, Text = a.Subject, Wrote = a.Body,
                Title = a.Lead != null ? a.Lead.Name : a.Contact != null ? a.Contact.Name : a.Deal != null ? a.Deal.Name : "",
            }), r => r.Text);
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
            // Each deal's latest move. The first is where it was made, and one that was closed was won or lost.
            where (d.IsWon == null || d.ClosedAtUtc >= news.Until) && move.FromStageName != null
                && !_db.DealStageChanges.Any(later => later.DealId == move.DealId && later.ChangedAtUtc > move.ChangedAtUtc && later.ChangedAtUtc < news.Until)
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
        // Whoever came by an application is told as decided.
        var members = _db.ClubMembers.Where(m => m.OrganizationId == news.OrganizationId && m.ErasedAtUtc == null && m.JoinedAtUtc >= news.Since && m.JoinedAtUtc < news.Until && m.JoinedAtUtc <= DateTime.UtcNow);
        await news.AddAsync("new_member", "member",
            members.Where(m => !applications.Any(a => a.MemberId == m.Id)).Select(m => new Row { Id = m.Id, When = m.JoinedAtUtc, By = null, Title = m.FirstName + " " + m.LastName, Text = m.Tier }),
            r => r.Text, (await members.CountAsync(news.Ct), 0));
        // As the board has it today: a mark that the member's date or status has overtaken is no news, and one on a locker or a berth says nothing of the membership.
        var marks = (await (from r in _db.ClubRenewals
                            join m in _db.ClubMembers.OnTheBoard(_db) on r.MemberId equals m.Id
                            where r.OrganizationId == news.OrganizationId && r.Source == RenewalSources.Membership && r.SubscriptionId == null
                                && r.StageSetAtUtc >= news.Since && r.StageSetAtUtc < news.Until
                            select new { r.Id, r.Source, r.Stage, r.EndsAtUtc, m.Status, m.RenewsAtUtc }).ToListAsync(news.Ct))
            .Where(r => (RenewalMarks.StageByMember(r.Source, r.EndsAtUtc, r.Status, r.RenewsAtUtc) ?? r.Stage) == r.Stage).Select(r => r.Id).ToList();
        // Each has a number of its own: one that counts both would tell a loss as a success.
        IQueryable<Row> Renewals(string stage) =>
            from r in _db.ClubRenewals
            join m in _db.ClubMembers on r.MemberId equals m.Id
            where marks.Contains(r.Id) && r.Stage == stage
            select new Row
            {
                Id = m.Id, When = r.StageSetAtUtc, By = r.StageSetByUserId, ByName = r.StageSetByName,
                Title = m.FirstName + " " + m.LastName, Ends = stage == RenewalStages.Renewed ? r.RenewedUntilUtc : null,
            };
        await news.AddAsync("member_not_renewing", "member", Renewals(RenewalStages.Lapsed), _ => "will not renew");
        await news.AddAsync("membership_renewed", "member", Renewals(RenewalStages.Renewed), r => r.Ends == null ? "renewed" : $"renewed until {news.At(r.Ends, "d MMM yyyy")}");

        // A private event's hold on a space is no booking anybody made.
        var bookings = _db.ClubReservations.Where(b => b.OrganizationId == news.OrganizationId && b.PrivateEventId == null);
        // Who cancelled is kept by name only, with a mark behind it when it was done through Claude. A name that a colleague has too, or had when they
        // booked something here, does not say which of them it was, and then neither does the answer.
        var me = await _db.Users.Where(u => u.Id == news.UserId).Select(u => u.Name).FirstAsync(news.Ct);
        var throughClaude = $"{me} (Claude)";
        var alone = !await _db.OrganizationMembers.AnyAsync(m => m.OrganizationId == news.OrganizationId && m.UserId != news.UserId && m.User.Name == me, news.Ct)
            && !await bookings.AnyAsync(b => b.CreatedByUserId != null && b.CreatedByUserId != news.UserId && (b.CreatedByName == me || b.CreatedByName == throughClaude), news.Ct);
        var oneOfThem = $"{me} (you or a colleague of the same name)";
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
                Id = b.Id, When = b.CancelledAtUtc, By = alone && (b.CancelledByName == me || b.CancelledByName == throughClaude) ? news.UserId : null,
                ByName = !alone && (b.CancelledByName == me || b.CancelledByName == throughClaude) ? oneOfThem : b.CancelledByName, Title = b.MemberName,
                Text = b.ResourceName, State = b.Status, Starts = b.StartAtUtc, Ends = b.EndAtUtc, People = b.PartySize,
            }), Booking);

        // An event is told once, with how many signed up, and counted by the sign-ups.
        var signups = _db.ClubEventRegistrations.Where(r => r.OrganizationId == news.OrganizationId && r.RegisteredAtUtc >= news.Since && r.RegisteredAtUtc < news.Until && r.Status != RegistrationStatuses.Cancelled);
        await news.AddAsync("event_signup", "event",
            from s in signups.Where(r => r.CreatedByUserId != news.UserId).GroupBy(r => r.EventId)
                .Select(g => new { EventId = g.Key, Last = g.Max(r => r.RegisteredAtUtc), People = g.Count(), Waiting = g.Count(r => r.Status == RegistrationStatuses.Waitlisted) })
            join e in _db.ClubEvents on s.EventId equals e.Id
            select new Row { Id = e.Id, When = s.Last, By = null, Title = e.Name, Starts = e.StartAtUtc, People = s.People, Waiting = s.Waiting },
            r => $"{r.People} signed up for {news.At(r.Starts)}{(r.Waiting == 0 ? "" : $", {r.Waiting} of them on the waiting list")}",
            (await signups.CountAsync(news.Ct), await signups.CountAsync(r => r.CreatedByUserId == news.UserId, news.Ct)));
    }
}
