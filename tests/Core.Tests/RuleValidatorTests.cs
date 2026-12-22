using Core.Rules;

namespace Core.Tests;

public class RuleValidatorTests
{
    // The 5 seeded words (007_reference_data.sql, block 9).
    private static readonly RuleAttributeInfo[] Seeded =
    {
        new("Creator",      RuleAttributeKind.UserRef, "document.creatorId",       null),
        new("Stakeholder",  RuleAttributeKind.UserRef, "document.stakeholders.id", null),
        new("Category",     RuleAttributeKind.Tree,    "document.category",        null),
        new("Organisation", RuleAttributeKind.Tree,    "document.organisation",    null),
        new("Region",       RuleAttributeKind.Tree,    "document.region",          null),
    };

    // The real mapping file, so the seeded words are checked against what is really indexed.
    private static readonly MappingFields Fields =
        MappingFields.FromFile(RepoFiles.Get("es", "tenant-template", "index_v1.json"));

    private static RuleValidator Validator(params RuleAttributeInfo[] extra) =>
        new(Seeded.Concat(extra), Fields);

    private const int PO = 2, Contract = 5;

    // The 3 seeded rules of one type (007 blocks 10-11): Full / Admin AnyOf + Restricted NoneOf, Semi, default.
    private static List<AccessRuleInfo> SeededRules(int docTypeId, string rule1)
    {
        int Activity(int level) => docTypeId * 1000 + level;     // 1 Full, 2 Semi, 3 Admin, 4 Restricted
        int id = docTypeId * 10;
        return new List<AccessRuleInfo>
        {
            new(id + 1, docTypeId, 1, false, rule1, new List<RuleCondition>
            {
                new(Activity(1), ConditionType.AnyOf),
                new(Activity(3), ConditionType.AnyOf),
                new(Activity(4), ConditionType.NoneOf),
            }),
            new(id + 2, docTypeId, 2, false, "Creator | Stakeholder", new List<RuleCondition>
            {
                new(Activity(2), ConditionType.AnyOf),
            }),
            new(id + 3, docTypeId, 3, true, "Creator", new List<RuleCondition>()),
        };
    }

    private static List<AccessRuleInfo> AllSeededRules() =>
        SeededRules(1, "Creator | Stakeholder | Organisation")
            .Concat(SeededRules(2, "Creator | Stakeholder | (Category & Organisation)"))
            .Concat(SeededRules(3, "Creator | Stakeholder | Organisation"))
            .Concat(SeededRules(4, "Creator | Stakeholder | Organisation"))
            .Concat(SeededRules(5, "Creator | Stakeholder | (Category & Organisation & Region)"))
            .ToList();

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
        Assert.Equal(2, errors.Count);   // pathIds and mapped.id both missing
        Assert.All(errors, e => Assert.Contains("document.supplier.", e.Message));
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
}
