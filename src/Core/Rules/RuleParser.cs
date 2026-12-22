namespace Core.Rules;

/// <summary>Thrown when rule text cannot be parsed. Position is 1-based (first character = 1).</summary>
public sealed class RuleParseException(string message, int position) : Exception(message)
{
    public int Position { get; } = position;
}

/// <summary>
/// Turns rule text into a RuleNode tree (ADR-003).
/// Allowed: words (letters, digits, _; must start with a letter), &amp;, |, ( and ).
/// Decision 1 (Dec 23): &amp; and | may NOT be mixed at the same level. Brackets are compulsory:
///   "Creator | (Category &amp; Organisation)"  OK
///   "Creator | Category &amp; Organisation"    error
/// Words are case-sensitive; whether a word exists is checked by RuleValidator, not here.
/// </summary>
public static class RuleParser
{
    public static RuleNode Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new RuleParseException("Rule text is empty.", 0);

        var reader = new TokenReader(Tokenize(text), text.Length + 1);
        var node = ParseExpression(reader, insideBrackets: false);

        if (!reader.AtEnd)
        {
            var t = reader.Peek;
            throw t.Kind == TokenKind.Close
                ? new RuleParseException($"Unexpected ')' at position {t.Position}.", t.Position)
                : new RuleParseException($"Expected '&', '|' or end of rule at position {t.Position}, found '{t.Text}'.", t.Position);
        }
        return node;
    }

    public static bool TryParse(string? text, out RuleNode? node, out string? error)
    {
        try
        {
            node = Parse(text);
            error = null;
            return true;
        }
        catch (RuleParseException ex)
        {
            node = null;
            error = ex.Message;
            return false;
        }
    }

    // expression := operand ( op operand )*      -- every op at one level must be the same
    private static RuleNode ParseExpression(TokenReader r, bool insideBrackets)
    {
        var parts = new List<RuleNode> { ParseOperand(r) };
        TokenKind? op = null;

        while (!r.AtEnd && r.Peek.Kind is TokenKind.And or TokenKind.Or)
        {
            var t = r.Next();
            if (op is null)
                op = t.Kind;
            else if (op != t.Kind)
                throw new RuleParseException(
                    $"'&' and '|' are mixed at the same level (position {t.Position}). Add brackets, e.g. A | (B & C).",
                    t.Position);

            parts.Add(ParseOperand(r));
        }

        // Inside brackets the next token must be ')': report anything else clearly.
        if (insideBrackets && !r.AtEnd && r.Peek.Kind != TokenKind.Close)
        {
            var t = r.Peek;
            throw new RuleParseException($"Expected '&', '|' or ')' at position {t.Position}, found '{t.Text}'.", t.Position);
        }

        return op switch
        {
            null => parts[0],
            TokenKind.And => new AndNode(parts),
            _ => new OrNode(parts)
        };
    }

    // operand := word | '(' expression ')'
    private static RuleNode ParseOperand(TokenReader r)
    {
        if (r.AtEnd)
            throw new RuleParseException("Rule ends where a word or '(' was expected.", r.EndPosition);

        var t = r.Next();
        switch (t.Kind)
        {
            case TokenKind.Word:
                return new WordNode(t.Text);

            case TokenKind.Open:
                if (!r.AtEnd && r.Peek.Kind == TokenKind.Close)
                    throw new RuleParseException($"Empty brackets at position {t.Position}.", t.Position);

                var inner = ParseExpression(r, insideBrackets: true);
                if (r.AtEnd)
                    throw new RuleParseException($"Missing ')' for the '(' at position {t.Position}.", t.Position);
                r.Next();   // the ')'
                return inner;

            default:
                throw new RuleParseException($"Expected a word or '(' at position {t.Position}, found '{t.Text}'.", t.Position);
        }
    }

    // ------------------------------------------------------------------ tokens

    private enum TokenKind { Word, And, Or, Open, Close }

    private readonly record struct Token(TokenKind Kind, string Text, int Position);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            int pos = i + 1;

            if (char.IsWhiteSpace(c)) { i++; continue; }

            switch (c)
            {
                case '&': tokens.Add(new Token(TokenKind.And, "&", pos)); i++; continue;
                case '|': tokens.Add(new Token(TokenKind.Or, "|", pos)); i++; continue;
                case '(': tokens.Add(new Token(TokenKind.Open, "(", pos)); i++; continue;
                case ')': tokens.Add(new Token(TokenKind.Close, ")", pos)); i++; continue;
            }

            if (char.IsAsciiLetter(c))
            {
                int start = i;
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_')) i++;
                tokens.Add(new Token(TokenKind.Word, text[start..i], pos));
                continue;
            }

            throw new RuleParseException(
                $"Unexpected character '{c}' at position {pos}. Allowed: words, &, |, ( and ).", pos);
        }
        return tokens;
    }

    private sealed class TokenReader(List<Token> tokens, int endPosition)
    {
        private int _index;
        public bool AtEnd => _index >= tokens.Count;
        public Token Peek => tokens[_index];
        public Token Next() => tokens[_index++];
        public int EndPosition => endPosition;
    }
}
