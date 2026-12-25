using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ACI.Application.Common;

namespace ACI.Application.Tests.Common;

public class LeadTrackerTests
{
    private static string SourceOf(string file, [CallerFilePath] string here = "") => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "..", "src", "app", file));

    /// <summary>The codes and words of one list in leadPipeline.ts, in its order.</summary>
    private static List<NamedChoice> InTheApp(string list)
    {
        var source = SourceOf("pages/leads/leadPipeline.ts");
        var body = Regex.Match(source, $@"export const {list}: Record<\w+, string> = \{{(.*?)\n\}};", RegexOptions.Singleline).Groups[1].Value;
        return Regex.Matches(body, @"(\w+): '([^']+)'").Select(m => new NamedChoice(m.Groups[1].Value, m.Groups[2].Value)).ToList();
    }

    [Fact]
    public void ItSaysTheStepsAndReasonsInTheAppsWords()
    {
        IReadOnlyList<NamedChoice> Asked(string field) => LeadTracker.Steps.SelectMany(s => s.Questions).Single(q => q.Field == field).Choices;

        LeadTracker.DropoutReasons.Should().Equal(InTheApp("DROPOUT_REASON_LABELS")).And.HaveCount(9);
        LeadTracker.RejectionReasons.Should().Equal(InTheApp("REJECTION_REASON_LABELS")).And.HaveCount(6);
        Asked("outreachStatus").Should().Equal(InTheApp("OUTREACH_LABELS"));
        Asked("contactOutcome").Should().Equal(InTheApp("OUTCOME_LABELS"));
        // The page asks "Contract sent?", so there the word is "Yes".
        Asked("contractStatus").Should().Equal(InTheApp("CONTRACT_LABELS").Select(c => c.Id == "yes" ? c with { Name = "Sent" } : c));
        Asked("contractSigned").Should().Equal(InTheApp("SIGNED_LABELS"));
        Asked("depositStatus").Should().Equal(InTheApp("DEPOSIT_LABELS"));
    }

    [Fact]
    public void ItNamesItsFieldsAsTheHistoryOfALeadDoes() =>
        LeadTracker.FieldNames.Should().Equal(Regex.Matches(SourceOf("i18n/locales/en/leadHistory.ts"), @"'leadHistory\.field\.pipeline\.(\w+)': '([^']+)'").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value));

    [Theory]
    [InlineData("pipeline.contractSigned", null, "pending", "Signature:  > Pending")]
    [InlineData("pipeline.contactOutcome", "follow_up", "meeting_scheduled", "Outcome of the contact: To be scheduled / follow-up > Meeting scheduled")]
    [InlineData("pipeline.dropoutReason", "other", "insufficient_time", "Reason for dropping out: Other Reason > Insufficient Time to Justify Membership")]
    [InlineData("pipeline.rejectionReason", null, "other", "Reason for declining:  > Other")]
    [InlineData("pipeline.meetingAttended", "true", "false", "Came to the meeting: Yes > No")]
    [InlineData("pipeline.contractSentDate", null, "2026-11-02", "Contract sent on:  > 2026-11-02")]
    [InlineData("pipeline.newStep", null, "some_code", "newStep:  > some_code")]
    [InlineData("status", "New", "Lost", "status: New > Lost")]
    public void AStepInTheHistoryIsInTheWordsPeopleRead(string field, string? from, string? to, string says) =>
        (LeadTracker.InWords(new(field, from, to)) is var said ? $"{said.Field}: {said.From} > {said.To}" : null).Should().Be(says);

    [Theory]
    [InlineData("""{"outreachStatus":"contacted","contactOutcome":"not_interested","dropoutReason":"too_soon"}""", "Unable to Commit or Plan This Far in Advance")]
    [InlineData("""{"contractStatus":"profile_rejected","rejectionReason":"no_capacity","dropoutReason":"too_soon"}""", "No capacity / waiting list")]
    [InlineData("""{"depositStatus":"not_paid","dropoutReason":"other","dropoutReasonOther":" Bought a boat elsewhere "}""", "Bought a boat elsewhere")]
    [InlineData("""{"outreachStatus":"contacted","contactOutcome":"follow_up","dropoutReason":"too_soon"}""", null)]
    [InlineData("""{"contactOutcome":"not_interested"}""", null)]
    [InlineData("not json", null)]
    public void ItSaysWhyALeadWasLost_InTheListOfWhoeverEndedIt(string pipeline, string? reason) =>
        LeadTracker.LossReason(pipeline).Should().Be(reason);

    [Theory]
    [InlineData("""{"outreachStatus":"contacted","outreachDate":"2026-11-02"}""", "2026-11-02 reached")]
    [InlineData("""{"outreachStatus":"attempted_no_answer","outreachDate":"2026-11-02"}""", "2026-11-02 tried, nobody answered")]
    [InlineData("""{"outreachStatus":"contacted","outreachDate":"2026-11-02","meetingDate":"2026-11-12T15:30","meetingAttended":true}""", "2026-11-12 they came to the meeting")]
    [InlineData("""{"outreachStatus":"contacted","outreachDate":"2026-11-02","meetingDate":"2026-11-12","meetingAttended":false}""", "2026-11-02 reached")]
    [InlineData("""{"meetingDate":"2026-12-01","meetingAttended":true}""", null)]
    [InlineData("""{"outreachStatus":"contacted"}""", null)]
    [InlineData("not json", null)]
    public void ItSaysWhenSomebodyWasLastInTouch_WhereItHasADay(string pipeline, string? last) =>
        (LeadTracker.LastContact(pipeline, new DateOnly(2026, 11, 20)) is { } said ? $"{said.Day:yyyy-MM-dd} {said.How}" : null).Should().Be(last);

    [Theory]
    [InlineData("""{"contractStatus":"yes","contractSentDate":"2026-11-02","contractSigned":"pending"}""", "sent 2026-11-02")]
    [InlineData("""{"contractStatus":"yes","contractSentDate":"2026-11-02","contractSigned":"yes","signatureDate":"2026-11-09"}""", "sent 2026-11-02, signed 2026-11-09")]
    [InlineData("""{"contractStatus":"yes"}""", "sent ")]
    [InlineData("""{"contractStatus":"yes","contractSentDate":"2026-11-02","contractSigned":"no"}""", null)]
    [InlineData("""{"contractStatus":"to_be_sent"}""", null)]
    [InlineData("not json", null)]
    public void ItSaysHowOurContractStands(string pipeline, string? contract) =>
        (LeadTracker.Contract(pipeline) is { } said ? $"sent {said.Sent:yyyy-MM-dd}{(said.Signed ? $", signed {said.SignedOn:yyyy-MM-dd}" : "")}" : null).Should().Be(contract);

    [Fact]
    public void WhoHasOurContractIsPastTheFirstSteps_WhetherAnybodyFilledThemInOrNot()
    {
        const string sent = """{"contractStatus":"yes","contractSentDate":"2026-11-02","contractSigned":"pending"}""";
        string? Next(string tracker, int from) => LeadNextStep.For(tracker, false, null, new DateOnly(2026, 11, 20), from)?.Kind;

        (Next(sent, 1), Next(sent, 4), Next(sent, 5)).Should().Be(("start_outreach", "chase_signature", "ask_deposit"));
        Next("""{"depositStatus":"paid","paymentDate":"2026-11-12"}""", 5).Should().Be("convert");
        Next("""{"contractStatus":"yes","contractSigned":"no"}""", 4).Should().Be("record_reason", "one that is lost has no next step");
    }

    [Fact]
    public void TheDayToGetInTouchAgainStandsWhereAMeetingWould()
    {
        LeadTracker.FollowUpDay("""{"contactOutcome":"follow_up","meetingDate":"2026-11-12"}""").Should().Be(new DateOnly(2026, 11, 12));
        LeadTracker.FollowUpDay("""{"contactOutcome":"meeting_scheduled","meetingDate":"2026-11-12"}""").Should().BeNull();
        LeadTracker.FollowUpDay("""{"contactOutcome":"follow_up"}""").Should().BeNull();
    }

    [Fact]
    public void ItReadsTheDepositOfOldLeads_AndPassesOverWhatItDoesNotKnow() =>
        LeadTracker.Describe("""{"contractSigned":"yes","signatureDate":"2026-03-04","depositPaid":false,"contactOutcome":"asked_to_wait","meetingAttended":null}""")
            .Should().Equal("Signature: Signed (2026-03-04)", "Deposit: Not paid yet");
}
