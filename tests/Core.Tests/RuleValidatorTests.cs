using Core.Rules;

namespace Core.Tests;

public class RuleValidatorTests
{
    private static readonly MappingFields Fields = TestData.Fields;
    private const int PO = TestData.PO, Contract = TestData.Contract;

    private static RuleValidator Validator(params RuleAttributeInfo[] extra) =>
        new(TestData.Seeded.Concat(extra), Fields);

    private static List<AccessRuleInfo> SeededRules(int docTypeId, string rule1) => TestData.SeededRules(docTypeId, rule1);
    private static List<AccessRuleInfo> AllSeededRules() => TestData.AllSeededRules();

    [Fact]
    public void Seeded_rules_for_all_five_types_are_valid()
    {
        var errors = Validator().Validate(AllSeededRules());
        Assert.Empty(errors);
    }

    [Fact]
    public void Mapping_file_has_the_fields_the_seeded_words_need()
    {
        Assert.True(Fields.Contains("document.creatorId"));
        Assert.True(Fields.Contains("document.stakeholders.id"));
        Assert.True(Fields.Contains("document.category.pathIds"));
        Assert.True(Fields.Contains("document.category.mapped.id"));
        Assert.True(Fields.Count > 100);
    }

    [Fact]
    public void Decision4_non_default_rule_without_AnyOf_is_an_error()
    {
        var rules = SeededRules(PO, "Creator | Stakeholder | (Category & Organisation)");
        rules[0] = rules[0] with { Conditions = new List<RuleCondition> { new(2004, ConditionType.NoneOf) } };

        var error = Assert.Single(Validator().Validate(rules));
        Assert.Equal(PO, error.DocTypeId);
        Assert.Contains("AnyOf", error.Message);
    }

    [Fact]
    public void Decision5_default_rule_with_conditions_is_an_error()
    {
        var rules = SeededRules(PO, "Creator | Stakeholder | (Category & Organisation)");
        rules[2] = rules[2] with { Conditions = new List<RuleCondition> { new(2002, ConditionType.AnyOf) } };

        var error = Assert.Single(Validator().Validate(rules));
        Assert.Contains("default rule", error.Message);
    }

    [Fact]
    public void Decision1_mixed_operators_without_brackets_is_an_error()
    {
        var rules = SeededRules(PO, "Creator | Category & Organisation");

        var error = Assert.Single(Validator().Validate(rules));
        Assert.Contains("mixed", error.Message);
    }

    [Theory]
    [InlineData("Creator | Categry")]        // typo
    [InlineData("creator | Stakeholder")]    // case-sensitive (decision a)
    public void Decision6_unknown_word_is_an_error(string text)
    {
        var rules = SeededRules(PO, text);

        var error = Assert.Single(Validator().Validate(rules));
        Assert.Contains("Unknown word", error.Message);
    }

    [Fact]
    public void Decision6_word_of_another_document_type_is_an_error()
    {
        // A PO-only word used in a Contract rule.
        var poOnly = new RuleAttributeInfo("NotBlanket", RuleAttributeKind.FixedValue, "document.subTypeId", PO);
        var rules = SeededRules(Contract, "Organisation & NotBlanket");

        var error = Assert.Single(Validator(poOnly).Validate(rules));
        Assert.Contains("belongs to document type 2", error.Message);
    }

    [Fact]
    public void Decision6_word_pointing_to_a_missing_field_is_an_error()
    {
        // The silent-leak case: a typo in EsField ("isConfidental").
        var typo = new RuleAttributeInfo("NotConfidential", RuleAttributeKind.FixedValue, "document.isConfidental", null);
        var rules = SeededRules(PO, "Organisation & NotConfidential");

        var error = Assert.Single(Validator(typo).Validate(rules));
        Assert.Contains("document.isConfidental", error.Message);
    }

    [Fact]
    public void Decision6_tree_word_must_follow_the_tree_shape_contract()
    {
        // document.supplier exists but has no pathIds / mapped.id, so it cannot be a Tree word.
        var notATree = new RuleAttributeInfo("Supplier", RuleAttributeKind.Tree, "document.supplier", null);
        var rules = SeededRules(PO, "Organisation & Supplier");

        var errors = Validator(notATree).Validate(rules);
        Assert.Equal(3, errors.Count);   // pathIds missing, mapped.id missing, no grant table (session 12)
        Assert.Equal(2, errors.Count(e => e.Message.Contains("document.supplier.")));
        Assert.Contains(errors, e => e.Message.Contains("no grant table"));
    }

    [Fact]
    public void Errors_block_only_their_own_document_type()
    {
        var rules = AllSeededRules();
        var broken = rules.FindIndex(r => r.DocTypeId == PO && r.Priority == 1);
        rules[broken] = rules[broken] with { Expression = "Creator | Categry" };

        var blocked = RuleValidator.BlockedDocTypes(Validator().Validate(rules));
        Assert.Equal(new[] { PO }, blocked.ToArray());
    }

    [Fact]
    public void A_list_value_with_greater_than_is_an_error()
    {
        var bad = new RuleAttributeInfo("BigTypes", RuleAttributeKind.FixedValue, "document.subTypeId", null, ">", "[1, 2]", true);
        var rules = SeededRules(PO, "Organisation & BigTypes");

        var error = Assert.Single(Validator(bad).Validate(rules));
        Assert.Contains("only works with == or !=", error.Message);
    }

    [Fact]
    public void IsArray_with_a_value_that_is_not_a_list_is_an_error()
    {
        var bad = new RuleAttributeInfo("SomeTypes", RuleAttributeKind.FixedValue, "document.subTypeId", null, "==", "2", true);
        var rules = SeededRules(PO, "Organisation & SomeTypes");

        var error = Assert.Single(Validator(bad).Validate(rules));
        Assert.Contains("not a JSON list", error.Message);
    }
}
