using LuminosaGraphNodeInspector.Source;

namespace LuminosaGraphNodeInspector.Tests;

public class LuaHighlighterTests
{
    [Fact]
    public void DetectsKeywordsNumbersStringsAndComments()
    {
        var lines = LuaHighlighter.Highlight(
            "local x = 42 -- comment\n" +
            "local s = \"hello\"\n" +
            "if x then return s end\n");

        var tokens = lines.SelectMany(l => l.Tokens).ToList();
        Assert.Contains(tokens, t => t.Kind == LuaTokenKind.Keyword && t.Text == "local");
        Assert.Contains(tokens, t => t.Kind == LuaTokenKind.Number && t.Text == "42");
        Assert.Contains(tokens, t => t.Kind == LuaTokenKind.String && t.Text == "\"hello\"");
        Assert.Contains(tokens, t => t.Kind == LuaTokenKind.Comment && t.Text == "-- comment");
        Assert.Equal(4, lines.Count); // three code lines plus the trailing line after \n
    }

    [Fact]
    public void LongCommentsAndStringsStayOutOfCode()
    {
        var lines = LuaHighlighter.Highlight(
            "--[[\nnot code\n]]\n" +
            "local s = [[line one\nline two]]\n");

        var tokens = lines.SelectMany(l => l.Tokens).ToList();
        Assert.DoesNotContain(tokens, t => t.Kind == LuaTokenKind.Keyword && t.Text == "not");
        Assert.Contains(tokens, t => t.Kind == LuaTokenKind.Comment);
        Assert.Contains(tokens, t => t.Kind == LuaTokenKind.String);
    }

    [Fact]
    public void CrLfDoesNotCreateExtraBlankLines()
    {
        var lines = LuaHighlighter.Highlight("local a = 1\r\nlocal b = 2\r\n");
        Assert.Equal(3, lines.Count); // trailing line after the final newline
        Assert.Contains(lines[0].Tokens, t => t.Text == "local");
        Assert.Contains(lines[1].Tokens, t => t.Text == "local");
    }
}
