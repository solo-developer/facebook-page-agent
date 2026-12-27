using System.Text.RegularExpressions;

namespace FbPageAgent;

/// <summary>
/// Removes Markdown that the AI adds despite its instructions, because Facebook shows the symbols
/// literally. Code keeps its content, so symbols such as **kwargs inside backticks survive.
/// Underscores are left alone because names such as __init__ are more likely than emphasis.
/// </summary>
public static partial class PlainText
{
    public static string FromMarkdown(string markdown)
    {
        var code = new List<string>();
        string Hide(string content)
        {
            code.Add(content);
            return $"\uE000{code.Count - 1}\uE001";
        }

        var text = markdown.ReplaceLineEndings("\n");
        text = CodeBlock().Replace(text, match => Hide(match.Groups[1].Value));
        text = InlineCode().Replace(text, match => Hide(match.Groups[1].Value));

        text = Rule().Replace(text, "");
        text = Heading().Replace(text, "$1");
        text = Bullet().Replace(text, "$1\u2022 ");
        text = Link().Replace(text, match =>
            match.Groups[1].Value == match.Groups[2].Value
                ? match.Groups[2].Value
                : $"{match.Groups[1].Value} ({match.Groups[2].Value})");
        text = Bold().Replace(text, "$1");
        text = Italic().Replace(text, "$1");
        text = ExtraBlankLines().Replace(text, "\n\n");

        return HiddenCode()
            .Replace(text, match => code[int.Parse(match.Groups[1].Value)])
            .Trim();
    }

    [GeneratedRegex(@"^[ \t]*```[^\n`]*\n(.*?)\n?[ \t]*```[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"(?<!`)`([^`\n]+)`(?!`)")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"\uE000([0-9]+)\uE001")]
    private static partial Regex HiddenCode();

    /// <summary>A line such as --- or ***.</summary>
    [GeneratedRegex(@"^[ \t]*([-*_])(?:[ \t]*\1){2,}[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex Rule();

    /// <summary>The space after # is what tells a heading from a hashtag.</summary>
    [GeneratedRegex(@"^ {0,3}#{1,6}[ \t]+([^\n]+?)(?:[ \t]+#+)?[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^([ \t]*)\*[ \t]+", RegexOptions.Multiline)]
    private static partial Regex Bullet();

    [GeneratedRegex(@"\[([^\]\n]+)\]\((https?://[^)\s]+)\)")]
    private static partial Regex Link();

    /// <summary>Skips expressions such as 2**8, which have no space before the asterisks.</summary>
    [GeneratedRegex(@"(?<![\w*])\*{2,3}(?=\S)([^\n]+?)(?<=[^\s(])\*{2,3}(?!\*)")]
    private static partial Regex Bold();

    [GeneratedRegex(@"(?<![\w*])\*(?=[\p{L}\p{N}""'\uE000])([^*\n]+?)(?<=[^\s(])\*(?![\w*])")]
    private static partial Regex Italic();

    [GeneratedRegex(@"\n[ \t]*(?:\n[ \t]*){2,}")]
    private static partial Regex ExtraBlankLines();
}
