using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace PatientBooking.Api.Tests;

// Flags PostgreSQL identifiers that would fold to lower case: every table, column, and schema name must be a double-quoted PascalCase identifier.
internal static partial class StaticSqlScanner
{
    // Always-reserved words, safe to accept anywhere. Words that double as column names (KEY, FIRST, SKIP, ...) are accepted only by ClauseWordAt.
    private static readonly FrozenSet<string> Keywords = FrozenSet.ToFrozenSet(
        [
            "AND",
            "ANY",
            "AS",
            "ASC",
            "BETWEEN",
            "BY",
            "CASE",
            "CONFLICT",
            "CONSTRAINT",
            "CROSS",
            "CURRENT_DATE",
            "CURRENT_TIMESTAMP",
            "DELETE",
            "DESC",
            "DISTINCT",
            "DO",
            "ELSE",
            "EXCLUDED",
            "EXISTS",
            "FALSE",
            "FETCH",
            "FOR",
            "FROM",
            "FULL",
            "GROUP",
            "HAVING",
            "ILIKE",
            "IN",
            "INNER",
            "INSERT",
            "INTERSECT",
            "INTO",
            "IS",
            "JOIN",
            "LATERAL",
            "LEFT",
            "LIKE",
            "LIMIT",
            "NOT",
            "NOTHING",
            "NOWAIT",
            "NULL",
            "NULLS",
            "OF",
            "OFFSET",
            "ON",
            "OR",
            "ORDER",
            "OUTER",
            "PARTITION",
            "RETURNING",
            "RIGHT",
            "SELECT",
            "SET",
            "THEN",
            "TRUE",
            "UNION",
            "UPDATE",
            "USING",
            "VALUES",
            "WHEN",
            "WHERE",
            "WITH",
        ],
        StringComparer.OrdinalIgnoreCase
    );

    private static readonly FrozenSet<string> TableIntroducers = FrozenSet.ToFrozenSet(
        ["FROM", "JOIN", "INTO", "UPDATE"],
        StringComparer.OrdinalIgnoreCase
    );

    // Words that may sit between a table introducer and the table name itself.
    private static readonly FrozenSet<string> TableModifiers = FrozenSet.ToFrozenSet(
        ["ONLY", "LATERAL", "SELECT"],
        StringComparer.OrdinalIgnoreCase
    );

    // These make a following UPDATE a lock or conflict clause (FOR UPDATE, FOR NO KEY UPDATE, DO UPDATE SET), not a table reference.
    private static readonly FrozenSet<string> NonTableUpdatePrefixes = FrozenSet.ToFrozenSet(
        ["FOR", "KEY", "DO"],
        StringComparer.OrdinalIgnoreCase
    );

    // Returns one message per violation; an empty list means the statement is safe for PostgreSQL's case folding.
    public static IReadOnlyList<string> Scan(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        List<string> violations = [];
        HashSet<string> aliases = new(StringComparer.OrdinalIgnoreCase);
        List<Token> tokens = Tokenize(sql);

        // Table aliases are declared after their first use in a SELECT list, so collect them before scanning.
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == TokenKind.Word && !IsKeywordAt(tokens, i) && IsTableAliasDeclaration(tokens, i))
            {
                aliases.Add(tokens[i].Text);
            }
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            if (token.Kind == TokenKind.Quoted)
            {
                if (!IsPascalCase(token.Text))
                {
                    violations.Add($"Quoted identifier \"{token.Text}\" is not PascalCase.");
                }
            }
            else if (token.Kind == TokenKind.Word)
            {
                ScanWord(tokens, i, aliases, violations);
            }
        }

        return violations;
    }

    // Finds the SQL string literals handed to raw SQL APIs and EF Core's SQL-fragment configuration methods.
    public static IReadOnlyList<string> ExtractSqlLiterals(string csharpSource)
    {
        ArgumentNullException.ThrowIfNull(csharpSource);

        List<string> literals = [];
        foreach (Match match in SqlCallPattern().Matches(csharpSource))
        {
            literals.Add(Unescape(match.Groups["lit"].Value));
        }

        foreach (Match match in CheckConstraintPattern().Matches(csharpSource))
        {
            literals.Add(Unescape(match.Groups["lit"].Value));
        }

        return literals;
    }

    private static void ScanWord(List<Token> tokens, int index, HashSet<string> aliases, List<string> violations)
    {
        string word = tokens[index].Text;

        bool isFollowedByParen = index + 1 < tokens.Count && tokens[index + 1].Text == "(";
        if (FollowsTableIntroducer(tokens, index))
        {
            // FROM/JOIN may take a set-returning function (unnest, generate_series); INTO/UPDATE never do.
            bool isTableFunction = isFollowedByParen &&
                (string.Equals(tokens[index - 1].Text, "FROM", StringComparison.OrdinalIgnoreCase) || string.Equals(
                    tokens[index - 1].Text,
                    "JOIN",
                    StringComparison.OrdinalIgnoreCase
                ));
            if (!TableModifiers.Contains(word) && !isTableFunction)
            {
                violations.Add($"Table reference '{word}' is not double-quoted.");
            }

            return;
        }

        if (IsKeywordAt(tokens, index) || IsTableAliasDeclaration(tokens, index))
        {
            return;
        }

        // Only a qualifier (alias before a dot) is exempt, so `b.id` and `AS id` are still flagged.
        bool isQualifier = index + 1 < tokens.Count && tokens[index + 1].Text == "." && aliases.Contains(word);
        if (!isFollowedByParen && !isQualifier)
        {
            violations.Add($"Identifier '{word}' is not double-quoted.");
        }
    }

    // Words that are ordinary column names elsewhere but keywords in one specific clause position.
    private static bool IsKeywordAt(List<Token> tokens, int index)
    {
        string word = tokens[index].Text;
        if (Keywords.Contains(word))
        {
            return true;
        }

        string? previous = index > 0 ? tokens[index - 1].Text : null;
        string? next = index + 1 < tokens.Count ? tokens[index + 1].Text : null;
        return word.ToUpperInvariant() switch
        {
            "KEY" => Is(previous, "FOR") || Is(previous, "NO"),
            "NO" => Is(previous, "FOR"),
            "SHARE" => Is(previous, "FOR") || Is(previous, "KEY"),
            "SKIP" => Is(next, "LOCKED"),
            "LOCKED" => Is(previous, "SKIP"),
            "ROWS" => Is(next, "ONLY") || Is(next, "BETWEEN") || Is(next, "WITH"),
            "ONLY" => Is(previous, "ROWS") || Is(previous, "ROW"),
            "RECURSIVE" => Is(previous, "WITH"),
            "FIRST" or "LAST" => Is(previous, "NULLS") || Is(previous, "FETCH"),
            "DEFAULT" => Is(next, "VALUES") || previous is "=" or "," or "(",
            "ALL" => Is(previous, "UNION") || Is(previous, "INTERSECT") || Is(previous, "EXCEPT") || next == "(",
            "OVER" => next == "(",
            "END" => OpenCaseCount(tokens, index) > 0,
            _ => false,
        };
    }

    private static bool Is(string? text, string expected) =>
        string.Equals(text, expected, StringComparison.OrdinalIgnoreCase);

    private static int OpenCaseCount(List<Token> tokens, int index)
    {
        int open = 0;
        for (int i = 0; i < index; i++)
        {
            if (tokens[i].Kind == TokenKind.Word)
            {
                open += Is(tokens[i].Text, "CASE") ? 1 : Is(tokens[i].Text, "END") ? -1 : 0;
            }
        }

        return open;
    }

    // True when the previous token starts a table reference, so this token is where the table name belongs.
    private static bool FollowsTableIntroducer(List<Token> tokens, int index)
    {
        if (
            index == 0 || tokens[index - 1].Kind != TokenKind.Word || !TableIntroducers.Contains(tokens[index - 1].Text)
        )
        {
            return false;
        }

        string introducer = tokens[index - 1].Text;
        string? beforeIntroducer = index >= 2 ? tokens[index - 2].Text : null;

        bool isUpdateClause = string.Equals(introducer, "UPDATE", StringComparison.OrdinalIgnoreCase) &&
            beforeIntroducer is not null && NonTableUpdatePrefixes.Contains(beforeIntroducer);
        bool isDistinctFrom = string.Equals(introducer, "FROM", StringComparison.OrdinalIgnoreCase) && string.Equals(
            beforeIntroducer,
            "DISTINCT",
            StringComparison.OrdinalIgnoreCase
        );
        return !isUpdateClause && !isDistinctFrom;
    }

    // A table alias sits right after a quoted table name ("Bookings" b) or after AS in that position; AS after a column is an output name, not an alias.
    private static bool IsTableAliasDeclaration(List<Token> tokens, int index)
    {
        if (index == 0)
        {
            return false;
        }

        Token previous = tokens[index - 1];
        if (previous.Kind == TokenKind.Quoted)
        {
            return FollowsTableIntroducer(tokens, index - 1);
        }

        return index >= 2 && previous.Kind == TokenKind.Word && Is(previous.Text, "AS") && tokens[index -
            2].Kind == TokenKind.Quoted && FollowsTableIntroducer(tokens, index - 2);
    }

    private static bool IsPascalCase(string identifier) =>
        string.Equals(identifier, "public", StringComparison.Ordinal) || PascalCasePattern().IsMatch(identifier);

    private static List<Token> Tokenize(string sql)
    {
        List<Token> tokens = [];
        foreach (Match match in TokenPattern().Matches(sql))
        {
            if (match.Groups["quoted"].Success)
            {
                string inner = match.Value[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
                tokens.Add(new Token(TokenKind.Quoted, inner));
            }
            else if (match.Groups["word"].Success)
            {
                tokens.Add(new Token(TokenKind.Word, match.Value));
            }
            else if (match.Groups["punct"].Success)
            {
                tokens.Add(new Token(TokenKind.Punct, match.Value));
            }
        }

        return tokens;
    }

    private static string Unescape(string literal)
    {
        int quote = literal.IndexOf('"', StringComparison.Ordinal);
        string prefix = literal[..quote];
        string text = literal[quote..];
        int delimiter = text.Length - text.TrimStart('"').Length;
        if (delimiter >= 3)
        {
            // Strip only the raw-literal delimiters; the SQL may itself end in a quoted name.
            return text[delimiter..^delimiter];
        }

        string body = text[1..^1];
        return prefix.Contains('@', StringComparison.Ordinal)
            ? body.Replace("\"\"", "\"", StringComparison.Ordinal)
            : EscapePattern().Replace(body, EscapeToText);
    }

    private static string EscapeToText(Match match) => match.Groups[1].Value switch
    {
        "n" or "r" or "t" => " ",
        var other => other,
    };

    [GeneratedRegex("""(?<ws>\s+)|(?<comment>--[^\n]*)|(?<string>'(?:[^']|'')*')|(?<quoted>"(?:[^"]|"")*")|(?<cast>::\s*\w+)|(?<param>[@:$]\w+|\{\w*\})|(?<word>[A-Za-z_]\w*)|(?<number>\d+(?:\.\d+)?)|(?<punct>.)""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex TokenPattern();

    [GeneratedRegex("^_*[A-Z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PascalCasePattern();

    [GeneratedRegex(@"\\(.)", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex EscapePattern();

    // Raw literal (any quote count, backreference closes it), verbatim, then regular string.
    [GeneratedRegex(""""\b(?:HasFilter|HasDefaultValueSql|HasComputedColumnSql|FromSql\w*|ExecuteSql\w*|SqlQuery\w*|NpgsqlCommand|NpgsqlBatchCommand|CommandText)\b(?:<[^>(]*>)?\s*[(=]\s*(?:sql\s*:\s*)?(?<lit>[$@]{0,2}(?<q>"{3,})[\s\S]*?\k<q>|[$@]{0,2}@"(?:[^"]|"")*"|[$@]{0,2}"(?:[^"\\]|\\.)*")"""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex SqlCallPattern();

    [GeneratedRegex(""""\bHasCheckConstraint\s*\(\s*(?:name\s*:\s*)?"(?:[^"\\]|\\.)*"\s*,\s*(?:sql\s*:\s*)?(?<lit>[$@]{0,2}(?<q>"{3,})[\s\S]*?\k<q>|[$@]{0,2}@"(?:[^"]|"")*"|[$@]{0,2}"(?:[^"\\]|\\.)*")"""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex CheckConstraintPattern();

    private enum TokenKind
    {
        Word,
        Quoted,
        Punct,
    }

    private readonly record struct Token(TokenKind Kind, string Text);
}
