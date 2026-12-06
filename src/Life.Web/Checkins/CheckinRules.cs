using System.Globalization;
using System.Text.Json.Nodes;
using Life.Web.Projects;

namespace Life.Web.Checkins;

public sealed record ScaleQuestion(string Code, string Text, IReadOnlyList<(int Value, string Name)> Scale);

/// <summary>
/// The questionnaires of Life: everything to tap, the server only takes answers that stand here.
/// Morning: how rested. Evening: how the day was, what cost strength, three good things.
/// Week: five statements on the areas of life, the bottleneck, and every two weeks the WHO-5. Pure, without a database.
/// </summary>
public static class CheckinRules
{
    public const int MaxGood = 1500;

    /// <summary>The WHO-5 comes back when the last one is at least this many days old.</summary>
    public const int WhoEveryDays = 13;

    /// <summary>Below this WHO-5 score a closer look is worth it.</summary>
    public const int WhoLow = 51;

    public static readonly IReadOnlyList<string> Kinds = ["morning", "evening", "week"];

    public static readonly ScaleQuestion Recovery = new("recovery", "Wie erholt fühlst du dich?", Scale(1, "leer", "müde", "okay", "gut", "voller Kraft"));

    public static readonly ScaleQuestion Day = new("day", "Wie war der Tag?", Scale(1, "mies", "zäh", "okay", "gut", "stark"));

    public static readonly IReadOnlyList<(string Code, string Name)> Drains =
    [
        ("appointments", "Termine"), ("customers", "Kunden"), ("team", "Team"), ("family", "Familie"), ("sleep", "zu wenig Schlaf"),
        ("body", "Körper"), ("brooding", "Grübeln"), ("screen", "Bildschirm"), ("nothing", "Nichts"),
    ];

    private static readonly IReadOnlyList<(int Value, string Name)> WhoScale =
        Scale(0, "zu keinem Zeitpunkt", "ab und zu", "etwas weniger als die Hälfte der Zeit", "etwas mehr als die Hälfte der Zeit", "meistens", "die ganze Zeit");

    private static readonly IReadOnlyList<(int Value, string Name)> AgreeScale = Scale(0, "stimmt nicht", "eher nicht", "teils", "eher", "stimmt");

    public static readonly IReadOnlyList<ScaleQuestion> Who =
    [
        new("who1", "In den letzten zwei Wochen war ich froh und guter Laune", WhoScale),
        new("who2", "In den letzten zwei Wochen habe ich mich ruhig und entspannt gefühlt", WhoScale),
        new("who3", "In den letzten zwei Wochen habe ich mich energisch und aktiv gefühlt", WhoScale),
        new("who4", "In den letzten zwei Wochen habe ich mich beim Aufwachen frisch und ausgeruht gefühlt", WhoScale),
        new("who5", "In den letzten zwei Wochen war mein Alltag voller Dinge, die mich interessieren", WhoScale),
    ];

    public static readonly IReadOnlyList<ScaleQuestion> Areas =
    [
        new("time", "Zeit: Ich habe über meine Stunden selbst bestimmt.", AgreeScale),
        new("people", "Menschen: Ich hatte echte Zeit mit Menschen, die mir wichtig sind.", AgreeScale),
        new("rest", "Ruhe: Ich hatte Raum zum Denken und habe etwas gelernt.", AgreeScale),
        new("body", "Körper: Ich habe mich bewegt, gut gegessen und genug geschlafen.", AgreeScale),
        new("money", "Geld: Geld hat mir diese Woche keine Sorgen gemacht.", AgreeScale),
    ];

    public static readonly IReadOnlyList<(string Code, string Name)> BottleneckChanges =
        [("solved", "gelöst"), ("smaller", "kleiner geworden"), ("same", "gleich geblieben"), ("bigger", "größer geworden")];

    /// <summary>The day a check-in belongs to: today, and for the weekly one the Monday.</summary>
    public static DateOnly DayFor(string kind, DateOnly today) => kind == "week" ? today.AddDays(-(((int)today.DayOfWeek + 6) % 7)) : today;

    /// <summary>
    /// Checks answers from a form. Unknown fields and values fall away, texts are shortened.
    /// Null when a required scale is missing. The WHO-5 is only required when it is due.
    /// </summary>
    public static JsonObject? Check(string? kind, IReadOnlyDictionary<string, IReadOnlyList<string>> form, bool withWho = false)
    {
        ArgumentNullException.ThrowIfNull(form);
        var answers = new JsonObject();
        bool Take(ScaleQuestion question)
        {
            var raw = First(form, question.Code);
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || question.Scale.All(s => s.Value != value))
            {
                return false;
            }

            answers[question.Code] = value;
            return true;
        }

        switch (kind)
        {
            case "morning":
                return Take(Recovery) ? answers : null;
            case "evening":
                if (!Take(Day))
                {
                    return null;
                }

                var drains = Drains.Select(d => d.Code).Where(code => form.GetValueOrDefault("drains")?.Contains(code) == true).ToList();
                if (drains.Count > 0)
                {
                    answers["drains"] = new JsonArray([.. drains.Select(d => (JsonNode)d)]);
                }

                if (CleanLines(First(form, "good")) is { Length: > 0 } good)
                {
                    answers["good"] = good;
                }

                return answers;
            case "week":
                if (!Areas.All(Take) || (withWho && !Who.All(Take)))
                {
                    return null;
                }

                var change = First(form, "bottleneck");
                if (BottleneckChanges.Any(c => c.Code == change))
                {
                    answers["bottleneck"] = change;
                }

                return answers;
            default:
                return null;
        }
    }

    /// <summary>WHO-5 in percent: the sum times four, 0 to 100. Null when one of the five is missing.</summary>
    public static int? Who5(JsonObject? answers)
    {
        var values = Who.Select(q => answers?[q.Code] is JsonValue value && value.TryGetValue<int>(out var number) && number is >= 0 and <= 5 ? number : (int?)null).ToList();
        return values.All(v => v is not null) ? values.Sum() * 4 : null;
    }

    public static bool WhoDue(DateOnly? last, DateOnly monday) => last is not { } day || monday.DayNumber - day.DayNumber >= WhoEveryDays;

    /// <summary>Which check-in fits the hour: morning before noon, evening from five, otherwise none.</summary>
    public static string? DueNow(int minuteOfDay, bool morningDone, bool eveningDone)
        => minuteOfDay < 12 * 60 ? (morningDone ? null : "morning") : minuteOfDay >= 17 * 60 && !eveningDone ? "evening" : null;

    /// <summary>Keeps line breaks, because the three good things come one per line. Everything else like every text.</summary>
    private static string CleanLines(string? input)
    {
        var lines = (input ?? "").Split('\n').Select(line => ProjectRules.Clean(line, 300)).Where(line => line.Length > 0).Take(10);
        var text = string.Join("\n", lines);
        return text.Length > MaxGood ? text[..MaxGood] : text;
    }

    private static string? First(IReadOnlyDictionary<string, IReadOnlyList<string>> form, string key) => form.TryGetValue(key, out var values) && values.Count > 0 ? values[0] : null;

    private static IReadOnlyList<(int Value, string Name)> Scale(int start, params string[] names) => [.. names.Select((name, index) => (start + index, name))];
}
