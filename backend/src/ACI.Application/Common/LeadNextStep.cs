using ACI.Application.Services;

namespace ACI.Application.Common;

/// <summary>
/// The one thing to do next for a lead, from what its tracker holds. A C# port of
/// <c>src/app/salesAgent/nextAction.ts</c>, which shows it on the lead's page and in My Work.
/// </summary>
/// <remarks>
/// The two are kept in step by tests on both sides that hash the outcome of every reachable
/// tracker (<c>nextAction.parity.json</c>), as the status rule is (<see cref="LeadStatusDerivation"/>).
/// Change one, and the other side's test fails until it matches.
/// </remarks>
public static class LeadNextStep
{
    /// <param name="Phase">1 to 5, as in <see cref="LeadPhases"/>.</param>
    /// <param name="Action">What to do, in one sentence.</param>
    /// <param name="Because">Why this is the next step.</param>
    /// <param name="Priority">The higher ones first.</param>
    public sealed record Step(int Phase, string Kind, string Action, string Because, int Priority);

    /// <summary>The next step, or null when nothing is owed: the lead became a customer, or is lost and the reason is recorded.</summary>
    /// <param name="lastContact">The workspace's day of the last contact.</param>
    /// <param name="today">The workspace's day.</param>
    /// <param name="from">The first phase to look at. The ones before are known to be done, whether anybody filled them in or not.</param>
    public static Step? For(string? pipelineState, bool isConverted, DateOnly? lastContact, DateOnly today, int from = 1)
    {
        if (isConverted) return null;
        var p = LeadStatusDerivation.ParsePipeline(pipelineState);
        bool Empty(string field) => string.IsNullOrEmpty(LeadPhases.Answer(pipelineState, field));

        if (FailureOf(p) is var (failedAt, label, rejected))
        {
            var (field, why) = rejected ? ("rejectionReason", "why the profile was rejected") : ("dropoutReason", "why they dropped out");
            var typed = LeadPhases.Answer(pipelineState, field) == "other" ? field + "Other" : field;
            // Below a meeting that is today: bookkeeping does not go before somebody about to walk in.
            return string.IsNullOrWhiteSpace(LeadPhases.Answer(pipelineState, typed))
                ? new(failedAt, "record_reason", $"Record {why}.", $"{label} is already on the lead, and the reason is still missing.", 95)
                : null;
        }

        switch (Array.IndexOf(LeadPhases.Completion(pipelineState), false, from - 1) + 1)
        {
            case 0:
                return new(5, "convert", "Convert this lead into a deal. The deposit is paid.", "Outreach, meeting, contract, signature, and deposit are all complete.", 90);

            case 1:
                if (string.IsNullOrEmpty(p.OutreachStatus))
                    return new(1, "start_outreach", "Make the first call and log whether they answered.", "Outreach has not started.", 70);
                if (p.OutreachStatus == "attempted_no_answer")
                    return lastContact == today
                        ? new(1, "try_again", "Try once more later today, at a different time. They were already called today.",
                            "A no-answer is not a lost lead. A second try belongs in a different part of the day, not on top of work that is already due.", 55)
                        : new(1, "try_again", "Call again at a different time of day. The last attempt had no answer.", "A no-answer is not a lost lead. The next step is another attempt.", 68);
                if (string.IsNullOrEmpty(p.ContactOutcome))
                    return new(1, "record_outcome", "Record what they said: meeting, follow-up, or not interested.", "They were contacted, and the outcome is not saved.", 72);
                if (p.ContactOutcome == "follow_up")
                    return new(1, "book_meeting", "Book the meeting. They asked for a follow-up.", "A follow-up without a date does not move the lead to Meeting.", 74);
                if (p.ContactOutcome == "meeting_scheduled" && Empty("meetingDate"))
                    return new(1, "add_meeting_date", "Add the meeting date.", "A meeting is scheduled, but the date is missing.", 76);
                return null;

            case 2:
                if (p.MeetingAttended == null && CalendarService.MeetingOf(pipelineState)?.Day is DateOnly day && day >= today)
                    return day == today
                        ? new(2, "hold_meeting", "The meeting is today. Hold it, then log whether they came.", "A meeting dated today is still ahead of logging the outcome.", 96)
                        : day == today.AddDays(1)
                            ? new(2, "prepare_meeting", $"Prepare for tomorrow's meeting on {day:yyyy-MM-dd}.", "The meeting is tomorrow.", 66)
                            : new(2, "prepare_meeting", $"Prepare for the meeting on {day:yyyy-MM-dd}.", "The meeting is still in the future.", 40);
                if (p.MeetingAttended == null)
                    return new(2, "log_attendance", "Log whether they came to the meeting.", "The meeting date has passed, or no date was saved, and attendance is blank.", 78);
                if (p.MeetingAttended == false)
                    return p.StillInterested == true
                        ? new(2, "reschedule", "Book another meeting. They missed the last one and are still interested.", "Attendance is still incomplete, and they have said they are interested.", 77)
                        : new(2, "reschedule", "Reschedule. A no-show is not a loss until they say they are out.", "They missed the meeting and interest is not recorded.", 77);
                return new(2, "record_interest", "Record whether they are still interested after the meeting.", "Attendance is logged and interest is not.", 76);

            case 3:
                if (string.IsNullOrEmpty(p.ContractStatus))
                    return new(3, "decide_contract", "Record the contract decision: send it, reject the profile, or mark them as no longer interested.", "The meeting went well and the contract step is empty.", 80);
                if (p.ContractStatus == "to_be_sent")
                    return new(3, "send_contract", "Send the contract.", "The contract is marked to be sent and has not gone out.", 84);
                if (p.ContractStatus == "yes")
                    return new(3, "record_sent_date", "Record the date the contract was sent.", "The contract is a yes, and the send date is missing.", 82);
                return null;

            case 4:
                if (p.ContractSigned == "pending")
                    return new(4, "chase_signature", "Follow up on the signature. It is still pending.", "The contract is out and it is not signed.", 86);
                if (string.IsNullOrEmpty(p.ContractSigned))
                    return new(4, "ask_signature", "Ask them to sign the contract.", "The contract is out and it is not signed.", 86);
                if (p.ContractSigned == "yes")
                    return new(4, "record_signature_date", "Record the signature date.", "The contract is signed and the date is missing.", 83);
                return null;

            default:
                return p.DepositStatus == "paid"
                    ? new(5, "record_payment_date", "Record the payment date.", "The deposit is paid and the date is missing.", 85)
                    : new(5, "ask_deposit", "Ask for the deposit.", "The contract is signed and the deposit is not paid.", 88);
        }
    }

    /// <summary>Where a lead said no, or was turned down (Rejected): the deepest phase that says so, whatever came after it.</summary>
    private static (int Phase, string Label, bool Rejected)? FailureOf(LeadStatusDerivation.Pipeline p) =>
        p.DepositStatus == "not_paid" ? (5, "Deposit never paid", false)
        : p.ContractSigned == "no" ? (4, "Contract declined", false)
        : p.ContractStatus == "profile_rejected" ? (3, "Profile rejected", true)
        : p.ContractStatus == "no_longer_interested" ? (3, "No longer interested", false)
        : p.StillInterested == false ? (2, "Not interested after the meeting", false)
        : p.ContactOutcome == "not_interested" ? (1, "Not interested at outreach", false)
        : null;
}
