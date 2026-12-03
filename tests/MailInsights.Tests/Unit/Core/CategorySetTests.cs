using FluentAssertions;
using MailInsights.Core.Categories;

namespace MailInsights.Tests.Unit.Core;

public class CategorySetTests
{
    private static CategoryDefinition Other => new(CategoryDefinition.OtherId, "Other", "Anything else that fits nothing.", ExtractionType.None, IsSystem: true, SortOrder: 9);

    [Fact]
    public void Orders_active_categories_by_sort_order_then_id()
    {
        var set = new CategorySet([Other, new(5, "B", "Second category here.", ExtractionType.None, SortOrder: 1), new(4, "A", "First category here.", ExtractionType.None, SortOrder: 1)]);

        set.Active.Select(c => c.Id).Should().Equal(4, 5, 1);
        set.Other.Id.Should().Be(CategoryDefinition.OtherId);
        set.HasUserCategories.Should().BeTrue();
    }

    [Fact]
    public void Duplicate_names_never_stop_a_run_ids_are_what_counts()
    {
        // The API rejects them, but a database edited by hand must not block every run.
        var set = new CategorySet([Other, new(4, "École", "First category here.", ExtractionType.None), new(5, "école", "Second category here.", ExtractionType.None)]);

        set.Active.Should().HaveCount(3);
        set.FindByName("ECOLE").Should().BeNull("accents matter");
        set.FindByName("ÉCOLE")!.Id.Should().Be(4, "the first in display order wins");
    }

    [Fact]
    public void Needs_exactly_one_system_category_and_unique_ids()
    {
        var noSystem = () => new CategorySet([new(4, "A", "First category here.", ExtractionType.None)]);
        var duplicateId = () => new CategorySet([Other, new(4, "A", "First category here.", ExtractionType.None), new(4, "B", "Second category here.", ExtractionType.None)]);

        noSystem.Should().Throw<ArgumentException>();
        duplicateId.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("École", "école", true)]
    [InlineData("Cafe\u0301", "Café", true)]
    [InlineData("Ecole", "École", false)]
    [InlineData(" Bills ", "bills", true)]
    public void Name_comparison_is_unicode_aware(string a, string b, bool same)
    {
        CategoryDefinition.SameName(a, b).Should().Be(same);
    }

    [Theory]
    [InlineData("4", 4)]
    [InlineData(" 4 ", 4)]
    [InlineData("99", null)]
    [InlineData("-4", null)]
    [InlineData("4.0", null)]
    [InlineData(null, null)]
    public void Resolve_accepts_only_active_ids_written_as_digits(string? text, int? expected)
    {
        var set = new CategorySet([Other, new(4, "A", "First category here.", ExtractionType.None)]);

        set.Resolve(text)?.Id.Should().Be(expected);
        if (expected is null)
        {
            set.Resolve(text).Should().BeNull();
        }
    }
}
