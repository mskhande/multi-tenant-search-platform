namespace Core.Rules;

/// <summary>
/// A parsed rule expression (ADR-003). Only three shapes exist:
/// a word ("Creator"), an AND of parts, an OR of parts.
/// "Creator | Stakeholder | (Category &amp; Organisation)"
///   = OR(Creator, Stakeholder, AND(Category, Organisation))
/// </summary>
public abstract record RuleNode
{
    /// <summary>Short text form, e.g. OR(Creator, AND(Category, Organisation)). For tests and logs.</summary>
    public abstract string Describe();

    /// <summary>Every word used in the rule, in order of first appearance, each once.</summary>
    public IReadOnlyList<string> Words()
    {
        var words = new List<string>();
        Collect(this, words);
        return words;

        static void Collect(RuleNode node, List<string> words)
        {
            switch (node)
            {
                case WordNode w:
                    if (!words.Contains(w.Word, StringComparer.Ordinal)) words.Add(w.Word);
                    break;
                case AndNode a:
                    foreach (var part in a.Parts) Collect(part, words);
                    break;
                case OrNode o:
                    foreach (var part in o.Parts) Collect(part, words);
                    break;
            }
        }
    }
}

public sealed record WordNode(string Word) : RuleNode
{
    public override string Describe() => Word;
}

public sealed record AndNode(IReadOnlyList<RuleNode> Parts) : RuleNode
{
    public override string Describe() => "AND(" + string.Join(", ", Parts.Select(p => p.Describe())) + ")";
}

public sealed record OrNode(IReadOnlyList<RuleNode> Parts) : RuleNode
{
    public override string Describe() => "OR(" + string.Join(", ", Parts.Select(p => p.Describe())) + ")";
}
