using System;
using System.Collections.Generic;

namespace LuminosaGraphNodeInspector.Source;

internal enum LuaTokenKind
{
    Plain,
    Keyword,
    String,
    Comment,
    Number,
    Operator,
}

internal readonly record struct LuaToken(string Text, LuaTokenKind Kind);

internal sealed class LuaLine
{
    public readonly List<LuaToken> Tokens = new();
}

internal static class LuaHighlighter
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for",
        "function", "if", "in", "local", "nil", "not", "or", "repeat",
        "return", "then", "true", "until", "while",
    };

    internal static List<LuaLine> Highlight(string source)
    {
        var lines = new List<LuaLine> { new() };
        var text = (source ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];

            if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                var start = i;
                i += 2;
                if (i < text.Length && text[i] == '[')
                {
                    var close = LongBracketClose(text, i);
                    if (close != null)
                    {
                        i += close.Length;
                        var end = text.IndexOf(close, i, StringComparison.Ordinal);
                        i = end < 0 ? text.Length : end + close.Length;
                    }
                    else
                    {
                        while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
                    }
                }
                else
                {
                    while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
                }
                Append(lines, text.Substring(start, i - start), LuaTokenKind.Comment);
                continue;
            }

            if (c == '[')
            {
                var close = LongBracketClose(text, i);
                if (close != null)
                {
                    var start = i;
                    i += close.Length;
                    var end = text.IndexOf(close, i, StringComparison.Ordinal);
                    i = end < 0 ? text.Length : end + close.Length;
                    Append(lines, text.Substring(start, i - start), LuaTokenKind.String);
                    continue;
                }
            }

            if (c == '\'' || c == '"')
            {
                var quote = c;
                var start = i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\')
                    {
                        i = Math.Min(text.Length, i + 2);
                        continue;
                    }
                    if (text[i] == quote)
                    {
                        i++;
                        break;
                    }
                    if (text[i] == '\n' || text[i] == '\r') break;
                    i++;
                }
                Append(lines, text.Substring(start, i - start), LuaTokenKind.String);
                continue;
            }

            if (char.IsDigit(c) ||
                (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                var start = i;
                if (c == '0' && i + 1 < text.Length && (text[i + 1] == 'x' || text[i + 1] == 'X'))
                {
                    i += 2;
                    while (i < text.Length && Uri.IsHexDigit(text[i])) i++;
                }
                else
                {
                    while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                    if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
                    {
                        i++;
                        if (i < text.Length && (text[i] == '+' || text[i] == '-')) i++;
                        while (i < text.Length && char.IsDigit(text[i])) i++;
                    }
                }
                Append(lines, text.Substring(start, i - start), LuaTokenKind.Number);
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                var word = text.Substring(start, i - start);
                Append(lines, word, Keywords.Contains(word) ? LuaTokenKind.Keyword : LuaTokenKind.Plain);
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                var start = i++;
                while (i < text.Length && char.IsWhiteSpace(text[i]) && text[i] != '\n' && text[i] != '\r') i++;
                Append(lines, text.Substring(start, i - start), LuaTokenKind.Plain);
                continue;
            }

            var operatorLength = 1;
            if (i + 2 < text.Length &&
                (text.Substring(i, 3) == "..." || text.Substring(i, 3) == "..="))
            {
                operatorLength = 3;
            }
            else if (i + 1 < text.Length)
            {
                var two = text.Substring(i, 2);
                if (two == "==" || two == "~=" || two == "<=" || two == ">=" ||
                    two == ".." || two == "::")
                {
                    operatorLength = 2;
                }
            }
            Append(lines, text.Substring(i, operatorLength), LuaTokenKind.Operator);
            i += operatorLength;
        }

        return lines;
    }

    private static string LongBracketClose(string text, int openIndex)
    {
        var i = openIndex + 1;
        while (i < text.Length && text[i] == '=') i++;
        if (i >= text.Length || text[i] != '[') return null;
        return "]" + new string('=', i - openIndex - 1) + "]";
    }

    private static void Append(List<LuaLine> lines, string value, LuaTokenKind kind)
    {
        var start = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\n' && value[i] != '\r') continue;
            if (i > start)
            {
                lines[^1].Tokens.Add(new LuaToken(value.Substring(start, i - start), kind));
            }
            if (value[i] == '\r' && i + 1 < value.Length && value[i + 1] == '\n') i++;
            lines.Add(new LuaLine());
            start = i + 1;
        }
        if (start < value.Length)
        {
            lines[^1].Tokens.Add(new LuaToken(value.Substring(start), kind));
        }
    }
}
