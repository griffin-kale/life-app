using System.Text.Json.Nodes;
using Life.Web.Projects;

namespace Life.Web.Seasons;

/// <summary>
/// The five life tasks of a challenge day: one small task per area of life, so the challenge does not wreck the rest of life.
/// Claude prescribes them once per day; where it gives nothing usable, a fixed task steps in. Pure, without a database.
/// </summary>
public static class LifeTaskRules
{
    public const int MinText = 5;
    public const int MaxText = 90;
    public const int MaxNote = 300;

    public static readonly IReadOnlyList<(string Code, string Name)> Areas =
        [("body", "Körper"), ("people", "Menschen"), ("rest", "Ruhe"), ("money", "Geld"), ("time", "Zeit")];

    public static readonly IReadOnlyList<(string Code, string Name)> Brakes =
        [("appointments", "Termine"), ("energy", "Energie"), ("interruptions", "Störungen"), ("plan", "Plan unklar"), ("family", "Familie"), ("nothing", "Nichts")];

    /// <summary>Fixed tasks for when Claude does not answer. Small enough for a bad day; they rotate with the day of the challenge.</summary>
    private static readonly Dictionary<string, string[]> Fallback = new()
    {
        ["body"] = ["30 Liegestütze in drei Sätzen", "10 Minuten zügig spazieren", "3 Minuten Plank in Sätzen", "40 Kniebeugen in zwei Sätzen", "Eine Portion Gemüse zum Mittag"],
        ["people"] = ["10 Minuten mit deinen Liebsten, Handy in der Küche", "Einem Menschen sagen, was du an ihm schätzt", "Eine Sprachnachricht an einen Freund", "10 Minuten vorlesen oder zuhören, Handy weg", "Einem Menschen danken"],
        ["rest"] = ["5 Minuten zyklisches Seufzen", "5 Minuten Stille ohne Handy", "Drei gute Dinge aufschreiben", "10 Minuten Spaziergang ohne Kopfhörer", "Vor dem Schlafen 5 Minuten Atem"],
        ["money"] = ["Eine Abbuchung vom Konto prüfen", "Die Wochentöpfe ansehen", "Einen Bon festhalten", "Ein Abo prüfen, das du kaum nutzt", "Eine offene Rechnung prüfen"],
        ["time"] = ["Morgen den ersten Block im Kalender setzen", "Eine Sache auf Irgendwann schieben", "Den Schreibtisch für morgen leer machen", "Eine Aufgabe abgeben oder streichen", "Mails nach 18 Uhr zu lassen"],
    };

    public static string AreaName(string code) => Areas.FirstOrDefault(a => a.Code == code).Name ?? code;

    public static string BrakeName(string code) => Brakes.FirstOrDefault(b => b.Code == code).Name ?? code;

    public static IReadOnlyDictionary<string, string> FallbackFor(int dayNumber)
        => Areas.ToDictionary(a => a.Code, a => Fallback[a.Code][Math.Max(0, dayNumber - 1) % Fallback[a.Code].Length]);

    /// <summary>
    /// Checks Claude's prescription: one short sentence per area. Anything else is replaced by the fixed task for exactly that area.
    /// A bracket means a placeholder that was never given out; such a text is refused, so no "[Ort 1]" ever lands in Life.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Check(JsonObject? answer, int dayNumber)
    {
        var result = new Dictionary<string, string>(FallbackFor(dayNumber));
        foreach (var (code, _) in Areas)
        {
            if (answer?[code] is JsonValue value && value.TryGetValue<string>(out var raw)
                && ProjectRules.Clean(raw, MaxText + 1) is { Length: >= MinText and <= MaxText } text && text.IndexOfAny(['<', '>', '{', '}', '[', ']']) < 0)
            {
                result[code] = text;
            }
        }

        return result;
    }

    /// <summary>Only brakes from the fixed list, each once, in the order of the list.</summary>
    public static IReadOnlyList<string> CheckBrakes(IEnumerable<string>? chosen)
    {
        var picked = chosen?.ToHashSet(StringComparer.Ordinal) ?? [];
        return [.. Brakes.Select(b => b.Code).Where(picked.Contains)];
    }

    /// <summary>The prompt for today's five tasks. It names the weekday and the day of the challenge, never a date.</summary>
    public static string Prompt(int dayNumber, int days, string weekday, IEnumerable<string> recent)
    {
        ArgumentNullException.ThrowIfNull(recent);
        var before = recent.Take(15).Select(text => "- " + text).ToList();
        return string.Join("\n",
        [
            "CHALLENGE LEBEN",
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Der Mensch ist an Tag {dayNumber} von {days} einer Challenge mit täglichen Standards. Damit er dabei sein Leben nicht zerhaut, verordnest du ihm heute ({weekday}) genau eine kleine Aufgabe pro Lebensbereich: Körper, Menschen, Ruhe, Geld, Zeit."),
            "Regeln: jede Aufgabe 2 bis 10 Minuten, konkret und abhakbar, höchstens 10 Wörter, Verb oder Zahl vorn, du-Form. Er kann nicht tauschen, also nur, was heute sicher machbar ist. Keine Gesundheitsratschläge, nichts mit Geld ausgeben.",
            .. before.Count > 0 ? ["Nicht wiederholen, das gab es zuletzt:", .. before] : Array.Empty<string>(),
            "Antworte nur mit JSON: {\"body\": string, \"people\": string, \"rest\": string, \"money\": string, \"time\": string}. body = Körper, people = Menschen, rest = Ruhe, money = Geld, time = Zeit.",
        ]);
    }
}
