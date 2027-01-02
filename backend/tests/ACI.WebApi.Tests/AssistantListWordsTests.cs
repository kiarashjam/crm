using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.Services;
using Assistant.Search;

namespace ACI.WebApi.Tests;

/// <summary>The words that narrow a list: what they find, and what is said of those they only come near.</summary>
public class AssistantListWordsTests
{
    [Theory]
    [InlineData("Muller", "Céline Mueller")]
    [InlineData("müller", "MULLER & Söhne")]
    [InlineData("Bellerive", "Hôtel Belle Rive")]
    [InlineData("grand-pont, wein", "Weinhandlung Grand-Pont")]
    [InlineData("vermiet", "Raumvermietung")]
    [InlineData("", "Anything")]
    public void AWordIsThereHoweverItIsWritten(string words, string text) => new LookWords(words).AreIn(null, text).Should().BeTrue();

    [Fact]
    public void ATownIsTheSameOneInEveryLanguage_AndNoPartOfAnotherWord()
    {
        string[] Of(string town) => new[] { "Adhésion entreprise Keller", "Hôtel du Lac Sion", "Weinhandlung Sitten", "Bernard Favre", "Garage Perret, Bern", "Schweizerische Weinbörse" }.Where(text => new LookWords(town).AreIn(text)).ToArray();

        Of("Sion").Should().Equal("Hôtel du Lac Sion", "Weinhandlung Sitten");
        Of("Berne").Should().Equal("Garage Perret, Bern");
        Of("Schweiz").Should().Equal("Schweizerische Weinbörse");
        new LookWords("Favre Genf").AreIn("Yves Favre", "Genève").Should().BeTrue();

        (LookWords.IsSameTown("Geneva", " Genève"), LookWords.IsSameTown("Zuerich", "Zürich"), LookWords.IsSameTown("Lausanne", "1003 Lausanne")).Should().Be((true, true, false));
    }

    [Fact]
    public void WhatOnlySoundsLikeIt_IsNotInTheListAndIsTold()
    {
        var words = new LookWords("Yves Dupont");
        new[] { "Yves Dupont", "Yves Dupond", "Ives Dupont", "Yves Dupond", "Yves Keller", "Dupont SA" }.Where(name => words.AreIn(name)).Should().Equal("Yves Dupont");

        words.Left(1).Should().StartWith("Not in this list, because they are only spelt nearly like it: \"dupond\" (2), \"ives\" (1).").And.NotContain("Alone");
        words.Left(0).Should().EndWith("Nothing has all of these words. Alone: \"yves\" 3, \"dupont\" 2.");
    }

    [Fact]
    public void ALittleWordCountsToo_BecauseAFamilyMembershipIsNoFoundingMembership()
    {
        new LookWords("family membership").AreIn("Founding membership Dubois").Should().BeFalse();

        var madame = new LookWords("Madame Muller");
        madame.AreIn("Céline Müller").Should().BeFalse();
        madame.Left(0).Should().Be("Nothing has all of these words. Alone: \"madame\" 0, \"muller\" 1.");
    }

    [Theory]
    [InlineData("a seminar for 25 people", "seminar", "25")]
    [InlineData("famille de Madame Rochat", "Rochat")]
    [InlineData("family membership", "family", "membership")]
    [InlineData("adhésion famille", "adhésion", "famille")]
    [InlineData("de la", "de", "la")]
    [InlineData("079 555 12 12", "079 555 12 12")]
    public void InWhatWasSaid_OnlyTheWordsThatTellSomethingCount(string words, params string[] telling) => LookText.Telling(words).Should().Equal(telling);

    [Fact]
    public void OfOneWordOrWithNothingNear_ThereIsNothingToSay()
    {
        var words = new LookWords("Keller");
        words.AreIn("Zoé Zbinden").Should().BeFalse();
        words.Left(0).Should().BeNull();
        new LookWords(null).Left(0).Should().BeNull();
        new LookWords(null).Any.Should().BeFalse();
    }

    [Fact]
    public void OfSeveralWordingsOneIsEnough_BecauseEachWritesInTheirOwnLanguage()
    {
        var words = LookWords.OneOf(["company membership", "Firmenmitgliedschaft", "adhésion entreprise", " "]);

        new[] { "Company membership Keller", "Firmenmitgliedschaft Bianchi", "Adhesion entreprise Dubois", "Family membership Keller", "Firmenmitgliedschaften" }.Where(name => words.AreIn(name))
            .Should().Equal("Company membership Keller", "Firmenmitgliedschaft Bianchi", "Adhesion entreprise Dubois", "Firmenmitgliedschaften");
        words.Left(4).Should().BeNull();
        LookWords.OneOf(["Dupont", "Keller"]).AreIn("Yves Dupond").Should().BeFalse();

        var none = LookWords.OneOf(["family office", "bureau de famille", "Kanzlei"]);
        new[] { "Rossi family membership", "Office manager", "Fondation de Bellerive" }.Where(name => none.AreIn(name)).Should().BeEmpty();
        none.Left(0).Should().Be("Nothing has all the words of one wording. Alone: \"family\" 1, \"office\" 1; \"bureau\" 0, \"de\" 1, \"famille\" 0.");
    }

    [Fact]
    public void AListIsAskedInOneWordingOrInSeveral()
    {
        IReadOnlyList<string>? Read(string json) => JsonSerializer.Deserialize<AssistantDealQuery>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Words;

        Read("""{"words":"company membership"}""").Should().Equal("company membership");
        Read("""{"words":["wine","Wein",null]}""").Should().Equal("wine", "Wein");
        Read("""{"words":null}""").Should().BeNull();
    }

    [Fact]
    public void OnlyANameNamesARecord()
    {
        var lead = new SearchRecord("lead", "1", "Nora Keller", null, [new("name", "Nora Keller", 1), new("company", "Hotel Seeblick", 0.9), new("message", "A seminar in March", 0.6)]);
        bool Named(string word) => new LookWords(word).Name(lead);

        (Named("Kehler"), Named("seeblick"), Named("seminar")).Should().Be((true, true, false));
    }
}
