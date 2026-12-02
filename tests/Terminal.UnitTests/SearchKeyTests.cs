using Shouldly;
using Terminal.Modules.MarketRead;
using Xunit;

namespace Terminal.UnitTests;

public sealed class SearchKeyTests
{
    [Theory]
    [InlineData("GARANTİ", "garanti")]
    [InlineData("Garantı", "garanti")]
    [InlineData("ŞİŞE ve Cam", "sise ve cam")]
    [InlineData("Ereğli Demir-Çelik", "eregli demir celik")]
    [InlineData("Tüpraş–Türkiye", "tupras turkiye")]
    [InlineData("  A.Ş.  ", "a s")]
    [InlineData("Amazon.com, Inc.", "amazon com inc")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalize_folds_case_and_diacritics_and_collapses_separators(string? input, string expected) =>
        SearchKey.Normalize(input).ShouldBe(expected);

    [Fact]
    public void ForText_starts_every_word_with_a_space_so_contains_acts_as_a_word_prefix_match()
    {
        var text = SearchKey.ForText("GARAN", "Türkiye Garanti Bankası A.Ş.");

        text.ShouldBe(" garan turkiye garanti bankasi a s");
        text.Contains(" " + SearchKey.Normalize("garan"), StringComparison.Ordinal).ShouldBeTrue();
        text.Contains(" " + SearchKey.Normalize("anti"), StringComparison.Ordinal).ShouldBeFalse();
    }
}
