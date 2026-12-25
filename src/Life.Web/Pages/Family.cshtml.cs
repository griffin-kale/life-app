using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The house rules and the daily habits behind the family row on Heute (Peter, 25.12.2026). Fixed text, nothing is stored here.</summary>
public sealed class FamilyModel : PageModel
{
    public static readonly IReadOnlyList<(string Rule, string Consequence)> Rules =
    [
        ("Wir tun niemandem weh.", "Sonst: trennen, kurz runterkommen, dann fragen: Was hilft dir jetzt?"),
        ("Wir machen nichts kaputt.", "Sonst: Das Ding ist bis morgen weg. Beim Aufräumen helfen."),
        ("Stopp heißt Stopp.", "Sonst: Das Spiel ist für jetzt vorbei."),
    ];

    public static readonly IReadOnlyList<(string Habit, string How)> Habits =
    [
        ("10 Minuten mit jedem Kind allein", "Das Kind bestimmt das Spiel. Ohne Handy."),
        ("Konkret loben", "„Du hast gewartet, bis er fertig war.“"),
        ("Einmal ruhig ansagen, dann handeln", "Zu wütend? „Ich komme gleich wieder.“"),
    ];
}
