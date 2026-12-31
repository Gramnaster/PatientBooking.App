namespace PatientBooking.Api.Tests;

// Blanks comments and literals but keeps length, newlines and interpolation holes, so a match still maps to its line.
internal static class CSharpCodeMasker
{
    public static string Mask(string source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Scanner scanner = new(source);
        scanner.ScanCode(inHole: false);
        return new string(scanner.Output);
    }

    private sealed class Scanner(string source)
    {
        private int position;

        public char[] Output { get; } = source.ToCharArray();

        // Inside a hole, returns at the closing brace or format colon that ends the expression.
        public void ScanCode(bool inHole)
        {
            int depth = 0;
            while (position < source.Length)
            {
                char current = source[position];
                if (TrySkipNonCode(current, inHole))
                {
                    continue;
                }

                if (inHole)
                {
                    if (current is '(' or '[' or '{')
                    {
                        depth++;
                    }
                    else if (current is ')' or ']' or '}' && depth > 0)
                    {
                        depth--;
                    }
                    else if (current == '}' || (current == ':' && depth == 0 && Peek(1) != ':'))
                    {
                        return;
                    }
                    else if (current == ':' && Peek(1) == ':')
                    {
                        position++;
                    }
                }

                position++;
            }
        }

        private bool TrySkipNonCode(char current, bool inHole)
        {
            if (current == '/' && Peek(1) == '/')
            {
                BlankToLineEnd();
            }
            else if (current == '/' && Peek(1) == '*')
            {
                BlankBlockComment();
            }
            else if (current == '#' && !inHole && IsFirstOnLine())
            {
                // Directive text may hold a lone apostrophe.
                BlankToLineEnd();
            }
            else if (current == '\'')
            {
                BlankCharLiteral();
            }
            else
            {
                return current is '"' or '@' or '$' && TryScanString();
            }

            return true;
        }

        private bool TryScanString()
        {
            int quote = position;
            int dollars = 0;
            bool verbatim = false;
            for (; quote < source.Length && source[quote] is '$' or '@'; quote++)
            {
                dollars += source[quote] == '$' ? 1 : 0;
                verbatim |= source[quote] == '@';
            }

            if (quote >= source.Length || source[quote] != '"')
            {
                return false;
            }

            Blank(quote - position);
            int quotes = Run('"');
            if (!verbatim && quotes >= 3)
            {
                ScanRaw(quotes, dollars);
            }
            else
            {
                ScanQuoted(verbatim, dollars > 0);
            }

            return true;
        }

        private void ScanQuoted(bool verbatim, bool interpolated)
        {
            Blank(1);
            while (position < source.Length)
            {
                char current = source[position];
                if (current == '"')
                {
                    if (verbatim && Peek(1) == '"')
                    {
                        Blank(2);
                        continue;
                    }

                    Blank(1);
                    return;
                }

                if (!verbatim && current is '\r' or '\n')
                {
                    return;
                }

                if (!verbatim && current == '\\')
                {
                    Blank(2);
                }
                else if (interpolated && current is '{' or '}' && Peek(1) == current)
                {
                    Blank(2);
                }
                else if (interpolated && current == '{')
                {
                    ScanHole(1);
                }
                else
                {
                    Blank(1);
                }
            }
        }

        private void ScanRaw(int quotes, int dollars)
        {
            Blank(quotes);
            while (position < source.Length)
            {
                char current = source[position];
                if (current == '"')
                {
                    int run = Run('"');
                    Blank(run);
                    if (run >= quotes)
                    {
                        return;
                    }
                }
                else if (dollars > 0 && current == '{')
                {
                    // Fewer braces than dollars are text; extra outer ones are text too.
                    int run = Run('{');
                    if (run >= dollars)
                    {
                        Blank(run - dollars);
                        ScanHole(dollars);
                    }
                    else
                    {
                        Blank(run);
                    }
                }
                else
                {
                    Blank(1);
                }
            }
        }

        private void ScanHole(int braces)
        {
            Blank(braces);
            ScanCode(inHole: true);

            // Anything left before the closing brace is a format clause, which is literal text.
            while (position < source.Length && source[position] != '}')
            {
                Blank(1);
            }

            Blank(braces);
        }

        private void BlankCharLiteral()
        {
            Blank(1);
            while (position < source.Length && source[position] is not ('\'' or '\r' or '\n'))
            {
                Blank(source[position] == '\\' ? 2 : 1);
            }

            if (Peek(0) == '\'')
            {
                Blank(1);
            }
        }

        private void BlankBlockComment()
        {
            int end = source.IndexOf("*/", position + 2, StringComparison.Ordinal);
            Blank((end < 0 ? source.Length : end + 2) - position);
        }

        private void BlankToLineEnd()
        {
            while (position < source.Length && source[position] is not ('\r' or '\n'))
            {
                Blank(1);
            }
        }

        private void Blank(int count)
        {
            for (int i = 0; i < count && position < source.Length; i++, position++)
            {
                if (source[position] is not ('\r' or '\n'))
                {
                    Output[position] = ' ';
                }
            }
        }

        private int Run(char value)
        {
            int length = 0;
            while (Peek(length) == value)
            {
                length++;
            }

            return length;
        }

        private char Peek(int offset) => position + offset < source.Length ? source[position + offset] : '\0';

        private bool IsFirstOnLine()
        {
            int index = position - 1;
            while (index >= 0 && source[index] is ' ' or '\t' or '\uFEFF')
            {
                index--;
            }

            return index < 0 || source[index] == '\n';
        }
    }
}
