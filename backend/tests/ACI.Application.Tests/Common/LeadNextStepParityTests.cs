using System.Text.Json;
using ACI.Application.Common;
using static ACI.Application.Tests.Common.LeadStatusParityTests;

namespace ACI.Application.Tests.Common;

/// <summary>
/// The next step the server names for a lead is the one the lead's page shows, case for case:
/// both run the inputs in src/app/salesAgent/nextAction.parity.json and compare the digest there,
/// as <see cref="LeadStatusParityTests"/> does for the status. nextAction.parity.test.ts is the other half.
/// </summary>
public class LeadNextStepParityTests
{
    [Fact]
    public void NamesTheSameNextStepAsTheBrowserForEveryReachableTracker()
    {
        var parity = Load("src/app/salesAgent/nextAction.parity.json");
        var today = DateOnly.Parse(parity.GetProperty("today").GetString()!);
        string Line(string json, bool converted = false, DateOnly? lastContact = null) =>
            LeadNextStep.For(json, converted, lastContact, today) is { } step
                ? string.Join('\t', json, step.Phase, step.Kind, step.Priority, step.Action, step.Because)
                : $"{json}\tnone";

        var lines = Combinations(parity.GetProperty("fields")).Select(json => Line(json))
            .Concat(parity.GetProperty("extra").EnumerateArray().Select(e => Line(
                e.GetProperty("pipelineState").GetString()!,
                e.TryGetProperty("isConverted", out var converted) && converted.GetBoolean(),
                e.TryGetProperty("lastContactedAt", out var day) ? DateOnly.Parse(day.GetString()!) : null)))
            .ToList();

        Dump("next", lines);
        var expected = parity.GetProperty("expected");
        (lines.Count, Digest(lines)).Should().Be((expected.GetProperty("cases").GetInt32(), expected.GetProperty("sha256").GetString()!));
    }
}
