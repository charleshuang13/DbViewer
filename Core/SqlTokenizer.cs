namespace DbViewer.Core;

public enum SqlTokenKind
{
    Word,
    Number,
    Text,
    Quoted,
    Symbol,
    Comment,
    Whitespace,
}

/// <summary>A single lexical token of a SQL script (words, literals, operators and comments).</summary>
public readonly struct SqlToken
{
    public SqlToken(SqlTokenKind kind, string text, int start, int end)
    {
        Kind = kind;
        Text = text;
        Start = start;
        End = end;
    }

    public SqlTokenKind Kind { get; }
    public string Text { get; }
    public int Start { get; }
    public int End { get; }

    public bool IsTrivia => Kind is SqlTokenKind.Comment or SqlTokenKind.Whitespace;
    public bool IsWord => Kind == SqlTokenKind.Word;
    public string Upper => Text.ToUpperInvariant();

    public bool Is(string word) => Kind == SqlTokenKind.Word && Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    public bool IsSymbol(string symbol) => Kind == SqlTokenKind.Symbol && Text == symbol;

    public override string ToString() => Text;
}

/// <summary>
/// Loose SQL tokenizer shared by the completion and explanation features. It does not validate
/// SQL, it only needs to keep strings/comments/identifiers intact so the assist features stay sane
/// while the user is half way through a statement.
/// </summary>
public static class SqlTokenizer
{
    public static List<SqlToken> Tokenize(string? sql)
    {
        var text = sql ?? string.Empty;
        var tokens = new List<SqlToken>();
        var i = 0;
        while (i < text.Length)
        {
            var start = i;
            var c = text[i];

            if (char.IsWhiteSpace(c))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Whitespace, text[start..i], start, i));
                continue;
            }

            if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Comment, text[start..i], start, i));
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                {
                    i++;
                }

                i = Math.Min(text.Length, i + 2);
                tokens.Add(new SqlToken(SqlTokenKind.Comment, text[start..i], start, i));
                continue;
            }

            if (c is '\'' or '"' or '`' or '[')
            {
                var closing = c == '[' ? ']' : c;
                i++;
                while (i < text.Length)
                {
                    if (text[i] == closing)
                    {
                        // doubled delimiters escape themselves: ''  ""  ``  ]]
                        if (i + 1 < text.Length && text[i + 1] == closing)
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                tokens.Add(new SqlToken(c == '\'' ? SqlTokenKind.Text : SqlTokenKind.Quoted, text[start..i], start, i));
                continue;
            }

            if (i + 1 < text.Length && IsTwoCharacterOperator(text[i], text[i + 1]))
            {
                i += 2;
                tokens.Add(new SqlToken(SqlTokenKind.Symbol, text[start..i], start, i));
                continue;
            }

            if (char.IsDigit(c))
            {
                i++;
                while (i < text.Length)
                {
                    var current = text[i];
                    if (char.IsLetterOrDigit(current) || current == '.')
                    {
                        i++;
                        continue;
                    }

                    if ((current is '+' or '-') && text[i - 1] is 'e' or 'E')
                    {
                        i++;
                        continue;
                    }

                    break;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Number, text[start..i], start, i));
                continue;
            }

            if (IsIdentifierStart(c))
            {
                i++;
                while (i < text.Length && IsIdentifierPart(text[i]))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Word, text[start..i], start, i));
                continue;
            }

            i++;
            tokens.Add(new SqlToken(SqlTokenKind.Symbol, text[start..i], start, i));
        }

        return tokens;
    }

    /// <summary>Returns the raw [start, end) range of the statement that contains <paramref name="position"/>.</summary>
    public static (int Start, int End) StatementBounds(string? sql, int position)
    {
        var text = sql ?? string.Empty;
        var start = 0;
        var end = text.Length;
        var depth = 0;
        foreach (var token in Tokenize(text))
        {
            if (token.IsTrivia)
            {
                continue;
            }

            if (token.IsSymbol("("))
            {
                depth++;
                continue;
            }

            if (token.IsSymbol(")"))
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (!token.IsSymbol(";") || depth != 0)
            {
                continue;
            }

            if (token.End <= position)
            {
                start = token.End;
            }
            else
            {
                end = token.Start;
                break;
            }
        }

        return (start, end);
    }

    /// <summary>True when the caret sits inside a comment or string literal (completion is not useful there).</summary>
    public static bool IsInsideCommentOrLiteral(IReadOnlyList<SqlToken> tokens, int position)
    {
        foreach (var token in tokens)
        {
            if (token.Kind == SqlTokenKind.Comment)
            {
                if (position >= token.Start && position <= token.End)
                {
                    return true;
                }
            }
            else if (token.Kind is SqlTokenKind.Text or SqlTokenKind.Quoted)
            {
                if (position > token.Start && position < token.End)
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool IsIdentifierStart(char c) =>
        char.IsLetter(c) || c is '_' or '$' or '#' or '@' or ':';

    internal static bool IsIdentifierPart(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '$' or '#' or '@';

    private static bool IsTwoCharacterOperator(char first, char second) =>
        (first, second) is ('<', '=') or ('>', '=') or ('<', '>') or ('!', '=') or ('|', '|') or (':', ':') or ('-', '>') or ('=', '>');
}

