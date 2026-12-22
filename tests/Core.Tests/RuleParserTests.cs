using Core.Rules;

namespace Core.Tests;

public class RuleParserTests
{
    [Theory]
    [InlineData("Creator", "Creator")]
    [InlineData("Creator | Stakeholder", "OR(Creator, Stakeholder)")]
    [InlineData("Category & Organisation & Region", "AND(Category, Organisation, Region)")]
    [InlineData("Creator | Stakeholder | (Category & Organisation)", "OR(Creator, Stakeholder, AND(Category, Organisation))")]
    [InlineData("Creator | Stakeholder | (Category & Organisation & Region)", "OR(Creator, Stakeholder, AND(Category, Organisation, Region))")]
    [InlineData("(Creator)", "Creator")]
    [InlineData("  Creator|Stakeholder  ", "OR(Creator, Stakeholder)")]
    [InlineData("(Category & Organisation) | (Region & Creator)", "OR(AND(Category, Organisation), AND(Region, Creator))")]
    [InlineData("Creator | (Category & (Organisation | Region))", "OR(Creator, AND(Category, OR(Organisation, Region)))")]
    public void Valid_rules_parse_to_the_expected_tree(string text, string expected)
    {
        Assert.Equal(expected, RuleParser.Parse(text).Describe());
    }

    [Theory]
    [InlineData("Creator | Category & Organisation", "mixed")]                 // decision 1
    [InlineData("Category & Organisation | Creator", "mixed")]
    [InlineData("Creator | (Category & Organisation | Region)", "mixed")]      // mixed inside brackets too
    [InlineData("", "empty")]
    [InlineData("   ", "empty")]
    [InlineData("Creator &", "ends")]
    [InlineData("& Creator", "Expected a word")]
    [InlineData("Creator && Stakeholder", "Expected a word")]
    [InlineData("(Creator | Stakeholder", "Missing ')'")]
    [InlineData("Creator | Stakeholder)", "Unexpected ')'")]
    [InlineData("()", "Empty brackets")]
    [InlineData("Creator Stakeholder", "Expected '&', '|' or end")]
    [InlineData("(Creator Stakeholder)", "Expected '&', '|' or ')'")]
    [InlineData("Region != 5", "Unexpected character")]
    public void Invalid_rules_are_rejected(string text, string messagePart)
    {
        var ex = Assert.Throws<RuleParseException>(() => RuleParser.Parse(text));
        Assert.Contains(messagePart, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Words_are_listed_once_in_order_of_first_use()
    {
        var words = RuleParser.Parse("Creator | (Category & Organisation) | Creator").Words();
        Assert.Equal(new[] { "Creator", "Category", "Organisation" }, words.ToArray());
    }

    [Fact]
    public void TryParse_returns_the_error_instead_of_throwing()
    {
        Assert.False(RuleParser.TryParse("Creator |", out var node, out var error));
        Assert.Null(node);
        Assert.NotNull(error);
    }
}
