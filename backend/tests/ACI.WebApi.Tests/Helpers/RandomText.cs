using System.Text.RegularExpressions;

namespace ACI.WebApi.Tests.Helpers;

/// <summary>
/// For tests that look for a number which must not be in an answer. Ids and the fractions of a second are random, and now
/// and then one of them holds "4711" by chance; the test then failed although the number was not there. So they are left
/// out before the look.
/// </summary>
internal static partial class RandomText
{
    /// <summary>24 or more letters a to f, digits and dashes in a row, with at least one letter (a long number alone stays), or what follows the seconds of a time.</summary>
    [GeneratedRegex("(?=[0-9-]*[a-fA-F])[0-9a-fA-F-]{24,}|(?<=[0-9]{2}:[0-9]{2}:[0-9]{2})[.][0-9]+")]
    private static partial Regex Chance();

    public static string WithoutRandomDigits(this string text) => Chance().Replace(text, "…");
}

public class RandomTextTests
{
    [Theory]
    [InlineData("""{"id":"0d5b18ea-82c6-4711-8441-9946acedf963"}""", """{"id":"…"}""")]
    [InlineData("""{"id":"495fedb7f9e6434711790eb15e7df857"}""", """{"id":"…"}""")]
    [InlineData("""{"at":"2027-01-01T08:40:40.1471156Z"}""", """{"at":"2027-01-01T08:40:40…Z"}""")]
    [InlineData("210000000003139471130009017", "210000000003139471130009017")]
    [InlineData("2027-12-26 to 2028-01-03: CHF 4711.00", "2027-12-26 to 2028-01-03: CHF 4711.00")]
    public void OnlyIdsAndFractionsOfASecondAreLeftOut(string text, string left) => text.WithoutRandomDigits().Should().Be(left);
}
