using System.Text.RegularExpressions;
using ACI.Application.Common;

namespace ACI.Application.Tests.Common;

/// <summary>
/// A test of the welcome letter (and of the lead newsletter) says it is a test above the letter:
/// in orange, with no box around it, so the letter shows as it will arrive.
/// </summary>
public class OnboardingTemplateTests
{
    private const string Note = "This is a test of your welcome email, for a sample member. Its links are examples.";

    [Fact]
    public void ATestsNote_SitsAtTheTopOfTheBody_InOrange_WithNoBoxAroundIt()
    {
        var html = OnboardingTemplate.WithBanner("<html><body style=\"margin:0\"><h1>Welcome</h1></body></html>", Note);

        var note = Regex.Match(html, "<body style=\"margin:0\"><div style=\"([^\"]*)\">" + Regex.Escape(Note) + "</div><h1>");
        note.Success.Should().BeTrue($"the note opens the body, before the letter: {html}");
        var style = note.Groups[1].Value;
        style.Should().Contain("color:#ea580c", "the note is in orange");
        style.Should().NotContain("background").And.NotContain("border", "no orange box around it");
    }

    [Fact]
    public void AFragmentWithNoBody_StartsWithTheNote_Escaped()
    {
        var html = OnboardingTemplate.WithBanner("<p>Hello</p>", "Test <for> Anna & Co");

        html.Should().StartWith("<div style=\"color:#ea580c;").And.Contain(">Test &lt;for&gt; Anna &amp; Co</div><p>Hello</p>");
    }
}
