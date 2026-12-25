using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ACI.Application.Common;

namespace ACI.Application.Tests.Common;

public class LeadTrackerTests
{
    /// <summary>The codes and words of one list in leadPipeline.ts, in its order.</summary>
    private static List<NamedChoice> InTheApp(string list, [CallerFilePath] string here = "")
    {
        var source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "..", "src", "app", "pages", "leads", "leadPipeline.ts"));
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

    [Theory]
    [InlineData("""{"outreachStatus":"contacted","contactOutcome":"not_interested","dropoutReason":"too_soon"}""", "Unable to Commit or Plan This Far in Advance")]
    [InlineData("""{"contractStatus":"profile_rejected","rejectionReason":"no_capacity","dropoutReason":"too_soon"}""", "No capacity / waiting list")]
    [InlineData("""{"depositStatus":"not_paid","dropoutReason":"other","dropoutReasonOther":" Bought a boat elsewhere "}""", "Bought a boat elsewhere")]
    [InlineData("""{"outreachStatus":"contacted","contactOutcome":"follow_up","dropoutReason":"too_soon"}""", null)]
    [InlineData("""{"contactOutcome":"not_interested"}""", null)]
    [InlineData("not json", null)]
    public void ItSaysWhyALeadWasLost_InTheListOfWhoeverEndedIt(string pipeline, string? reason) =>
        LeadTracker.LossReason(pipeline).Should().Be(reason);

    [Fact]
    public void ItReadsTheDepositOfOldLeads_AndPassesOverWhatItDoesNotKnow() =>
        LeadTracker.Describe("""{"contractSigned":"yes","signatureDate":"2026-03-04","depositPaid":false,"contactOutcome":"asked_to_wait","meetingAttended":null}""")
            .Should().Equal("Signature: Signed (2026-03-04)", "Deposit: Not paid yet");
}
