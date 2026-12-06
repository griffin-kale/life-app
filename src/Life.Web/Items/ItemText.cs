using System.Text.RegularExpressions;

namespace Life.Web.Items;

/// <summary>Title and note of an item: what the person writes themselves, checked and shortened. Pure, so tests check it directly.</summary>
public static partial class ItemText
{
    public const int MaxTitle = 200;
    public const int MaxNote = 4000;
    public const int MaxText = 8000;

    [GeneratedRegex(@"[\u0000-\u001f\u007f]")]
    private static partial Regex Control();

    [GeneratedRegex(@"[\u0000-\u0009\u000b-\u001f\u007f]")]
    private static partial Regex ControlExceptNewline();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyNewlines();

    /// <summary>One line without control characters. Null means: nothing to save.</summary>
    public static string? CleanTitle(string? input)
    {
        if (input is null)
        {
            return null;
        }

        var title = Whitespace().Replace(Control().Replace(input, " "), " ").Trim();
        title = title.Length > MaxTitle ? title[..MaxTitle].Trim() : title;
        return title.Length == 0 ? null : title;
    }

    /// <summary>Several lines, line breaks stay. Null means: empty the note.</summary>
    public static string? CleanNote(string? input)
    {
        if (input is null)
        {
            return null;
        }

        var note = input.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        note = ManyNewlines().Replace(ControlExceptNewline().Replace(note, " "), "\n\n").Trim();
        note = note.Length > MaxNote ? note[..MaxNote].Trim() : note;
        return note.Length == 0 ? null : note;
    }
}
