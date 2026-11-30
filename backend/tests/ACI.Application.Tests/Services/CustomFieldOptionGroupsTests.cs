using ACI.Application.DTOs;
using ACI.Application.Services;
using ACI.Domain.Entities;

namespace ACI.Application.Tests.Services;

/// <summary>
/// The families a select field's options are shown in, and the member interests catalogue added
/// to a field a club already has.
/// </summary>
public class CustomFieldOptionGroupsTests
{
    private static CustomFieldOptionGroupDto Family(string name, params string[] options) => new(name, options);

    [Fact]
    public void FamiliesFollowTheOptions_WhenAnOptionIsRenamedOrRemoved()
    {
        var families = new[] { Family("Sport", "Golf", "Tennis"), Family("Lifestyle", "Wine") };
        var kept = CustomFieldOptionGroups.Follow(families, new[] { "Tennis & padel", "golf", "Opera" });
        kept.Select(f => f.Name).Should().Equal("Sport", "Lifestyle");
        kept[0].Options.Should().Equal("golf");
        kept[1].Options.Should().BeEmpty();
    }

    [Fact]
    public void AnOptionIsInOneFamilyOnly_AndEachFamilyIsInTheFieldsOrder()
    {
        var cleaned = CustomFieldOptionGroups.Clean(new[] { Family("Sport", "Tennis", "golf", "Golf") }, new[] { "Golf", "Wine", "Tennis" });
        cleaned.IsSuccess.Should().BeTrue();
        cleaned.Value.Single().Options.Should().Equal("Golf", "Tennis");

        CustomFieldOptionGroups.Clean(new[] { Family("A", "Golf"), Family("B", "GOLF") }, new[] { "Golf" })
            .Error.Description.Should().Contain("in two families");
        CustomFieldOptionGroups.Clean(new CustomFieldOptionGroupDto?[] { null }, new[] { "Golf" })
            .Error.Description.Should().Contain("needs a name");
    }

    [Fact]
    public void FamiliesThatCannotBeRead_ShowTheOptionsAsOneList()
    {
        var field = new CustomFieldDefinition { Type = CustomFieldTypes.MultiSelect, OptionsJson = "[\"Golf\",\"Wine\"]", OptionGroupsJson = "not json" };
        CustomFieldOptionGroups.Read(field).Should().BeEmpty();
        CustomFieldOptionGroups.Sections(field).Should().ContainSingle().Which.Options.Should().Equal("Golf", "Wine");
    }

    [Fact]
    public void TheCatalogue_IsFourFamiliesOfTwentyFourInterests()
    {
        MemberInterests.Families.Select(f => (f.Name, f.Options.Count)).Should().Equal(
            ("Sport & Wellness", 8), ("Lifestyle", 7), ("Culture & Travel", 4), ("Business & Engagement", 5));
        MemberInterests.Options.Should().OnlyHaveUniqueItems().And.HaveCount(24);
        MemberInterests.Options.Should().OnlyContain(o => o.Length <= 120, "an option is at most 120 characters");
    }

    [Fact]
    public void TheCatalogueAdded_KeepsTheClubsOwnOptionsAndFamilies()
    {
        var merged = MemberInterests.Merge(
            new[] { "Opera", "WINE", "Golf", "Bridge" },
            new[] { Family("Outdoors", "Golf"), Family("lifestyle") });

        merged.Options.Take(4).Should().Equal("Opera", "WINE", "Golf", "Bridge");
        merged.Options.Should().HaveCount(4 + 22, "wine and golf were there already, ignoring case");
        merged.OptionsAdded.Should().NotContain(new[] { "Wine", "Golf" });

        merged.Groups.Select(g => g.Name).Should().Equal("Outdoors", "lifestyle", "Sport & Wellness", "Culture & Travel", "Business & Engagement");
        merged.Groups[0].Options.Should().Equal("Golf");
        merged.Groups[1].Options.Should().StartWith("WINE", "the club's own family of that name takes the catalogue's, as the club spells it");
        merged.Groups[2].Options.Should().NotContain("Golf").And.HaveCount(7);
        merged.Groups.SelectMany(g => g.Options).Should().NotContain(new[] { "Opera", "Bridge" }, "options of its own, the catalogue's or not, stay in no family unless they match one");
        merged.FamiliesAdded.Should().Equal("Sport & Wellness", "Culture & Travel", "Business & Engagement");
        merged.OptionsGrouped.Should().Equal("WINE");

        var again = MemberInterests.Merge(merged.Options, merged.Groups);
        again.OptionsAdded.Should().BeEmpty();
        again.FamiliesAdded.Should().BeEmpty();
        again.OptionsGrouped.Should().BeEmpty();
        again.Groups.Should().BeEquivalentTo(merged.Groups, o => o.WithStrictOrdering());
    }
}
