using System.Text.Json.Nodes;
using Life.Web.Claude;
using Life.Web.Items;

namespace Life.Tests;

public sealed class PseudonymizerTests
{
    private static readonly ProtectedName[] Names =
    [
        new("Carlotta", NameKind.Person), new("Musterwerk GmbH", NameKind.Company), new("Beispielstadt", NameKind.Place),
        new("Jonas Weber", NameKind.Person), new("Jonas", NameKind.Person),
    ];

    [Fact]
    public void Names_become_placeholders_and_come_back()
    {
        var pseudonymizer = new Pseudonymizer();
        var masked = pseudonymizer.Mask("Carlotta trifft Jonas Weber in Beispielstadt. Später ruft carlotta Jonas an.", Names);
        Assert.Equal("[Person 2] trifft [Person 1] in [Ort 1]. Später ruft [Person 2] [Person 3] an.", masked);

        var restored = pseudonymizer.Restore(JsonNode.Parse("""{"a":["[Person 1] und [Ort 1]"],"b":3}"""))!;
        Assert.Equal("Jonas Weber und Beispielstadt", restored["a"]![0]!.GetValue<string>());
        Assert.Equal(3, restored["b"]!.GetValue<int>());
    }

    [Fact]
    public void Word_borders_genitive_and_hyphen()
    {
        var masked = new Pseudonymizer().Mask("Carlottas Plan, das Musterwerk GmbH-Angebot und Carlottaweg bleiben", Names);
        Assert.Equal("[Person 1]s Plan, das [Firma 1]-Angebot und Carlottaweg bleiben", masked);
    }

    [Fact]
    public void Mail_phone_and_iban_are_replaced_dates_and_times_are_not()
    {
        var pseudonymizer = new Pseudonymizer();
        var masked = pseudonymizer.Mask("Mail an test.person@example.org, Tel. 0170 1234567 oder +49 30 1234567, IBAN DE89 3704 0044 0532 0130 00, Frist 2026-10-30 um 09:00, 15 Minuten", []);
        Assert.Equal("Mail an [E-Mail 1], Tel. [Telefon 1] oder [Telefon 2], IBAN [IBAN 1], Frist 2026-10-30 um 09:00, 15 Minuten", masked);
        Assert.Equal("+49 30 1234567", pseudonymizer.Restore("[Telefon 2]"));
    }

    [Fact]
    public void Unknown_placeholders_stay()
    {
        var pseudonymizer = new Pseudonymizer();
        pseudonymizer.Mask("Carlotta", Names);
        Assert.Equal("[Person 9] und Carlotta", pseudonymizer.Restore("[Person 9] und [Person 1]"));
    }

    [Fact]
    public void A_name_with_regex_characters_is_taken_literally()
    {
        var masked = new Pseudonymizer().Mask("Termin bei A.B (C) und bei AxB", [new ProtectedName("A.B (C)", NameKind.Company)]);
        Assert.Equal("Termin bei [Firma 1] und bei AxB", masked);
    }

    [Theory]
    [InlineData("  Steuer \t ordnen\n", "Steuer ordnen")]
    [InlineData("\u0000\u0007", null)]
    [InlineData(null, null)]
    public void A_title_is_one_line_without_control_characters(string? input, string? expected)
        => Assert.Equal(expected, ItemText.CleanTitle(input));

    [Fact]
    public void Title_and_note_are_cut_to_their_limits_and_notes_keep_line_breaks()
    {
        Assert.Equal(200, ItemText.CleanTitle(new string('x', 500))!.Length);
        Assert.Equal(4000, ItemText.CleanNote(new string('x', 9000))!.Length);
        Assert.Equal("eins\n\nzwei", ItemText.CleanNote("eins\r\n\r\n\r\n\r\nzwei\u0007"));
        Assert.Null(ItemText.CleanNote("  \n "));
    }
}
