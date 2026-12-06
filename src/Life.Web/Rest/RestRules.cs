namespace Life.Web.Rest;

public sealed record RestTemplate(string Kind, string Name, string Description, IReadOnlyList<int> Minutes, (double In, double After, double Out)? Pace = null);

public sealed record Cue(int Second, string Text);

/// <summary>
/// Rest: silence, guided breathing, NSDR (yoga nidra), Wim Hof breathing, winding down in the evening.
/// All texts belong to Life. The phone's own voice speaks them, gongs are made in the browser. Pure rules for the tests.
/// </summary>
public static class RestRules
{
    public static readonly IReadOnlyList<RestTemplate> Templates =
    [
        new("silence", "Stille", "Gong am Anfang und am Ende, dazwischen nur du.", [5, 10, 20]),
        new("breath", "Atem-Meditation", "Wenige Hinweise, die dich zum Atem zurückholen.", [5, 10, 20]),
        new("nsdr", "NSDR", "Tiefe Entspannung im Liegen: Atmung, dann durch den Körper wandern.", [10, 20]),
        new("wimhof", "Wim-Hof-Atmung", "Drei Runden: 30 tiefe Atemzüge, ausatmen und halten, 15 Sekunden einatmen und halten.", [12]),
        new("winddown", "Runterfahren", "Fünf Minuten zyklisches Seufzen, drei Minuten Stille, dann die Abendfragen.", [8], (2, 1, 6)),
    ];

    public static readonly IReadOnlyList<string> WimHofRules =
    [
        "Ich sitze oder liege an einem sicheren Ort.",
        "Ich bin nicht im Wasser und nicht in der Nähe von Wasser.",
        "Ich fahre nicht und bediene keine Maschine.",
    ];

    public const int WimHofRounds = 3;
    public const int WimHofBreaths = 30;
    public const double WimHofIn = 1.6;
    public const double WimHofOut = 1.4;
    public const int WimHofHold = 15;

    /// <summary>Under a minute nothing is kept. Three hours is the most one session can be.</summary>
    public const int MinSeconds = 60;
    public const int MaxSeconds = 3 * 3600;

    /// <summary>The weekly goal of the rest ring, as in 0.40.</summary>
    public const int WeekGoalMinutes = 60;

    private static readonly string[] Body =
    [
        "den linken Fuß", "die linke Wade und das Knie", "den linken Oberschenkel", "den rechten Fuß", "die rechte Wade und das Knie", "den rechten Oberschenkel",
        "das Becken und den Po", "den Bauch, der sich mit dem Atem hebt und senkt", "die Brust", "die linke Hand und den Arm", "die rechte Hand und den Arm",
        "die Schultern, lass sie sinken", "den Nacken", "den Kiefer, lass ihn locker", "die Augen und die Stirn", "den ganzen Körper auf einmal",
    ];

    private static readonly string[] Return =
    [
        "Wenn die Gedanken wandern, ist das normal. Bring die Aufmerksamkeit freundlich zurück zum Atem.",
        "Spür das Ausatmen bis zum Ende.",
        "Du musst nichts erreichen. Nur atmen und merken.",
    ];

    public static RestTemplate? Find(string? kind) => Templates.FirstOrDefault(t => t.Kind == kind);

    /// <summary>The cues of a guided session. Silence has none, Wim Hof runs on taps and needs no timed list.</summary>
    public static IReadOnlyList<Cue> Script(string kind, int minutes)
    {
        var end = minutes * 60;
        switch (kind)
        {
            case "breath":
            {
                var cues = new List<Cue>
                {
                    new(1, "Setz dich bequem hin. Die Augen dürfen zu. Atme ein paar Mal tief durch die Nase ein und lang aus."),
                    new(25, "Jetzt lass den Atem von allein kommen. Spür, wo du ihn am deutlichsten merkst."),
                };
                for (int t = 150, i = 0; t < end - 60; t += 150, i++)
                {
                    cues.Add(new(t, Return[i % Return.Length]));
                }

                cues.Add(new(end - 30, "Gleich ist es vorbei. Bewege langsam Finger und Füße."));
                return cues;
            }

            case "nsdr":
            {
                var cues = new List<Cue>
                {
                    new(1, "Leg dich auf den Rücken, die Arme neben den Körper. Schließ die Augen."),
                    new(20, "Atme tief durch die Nase ein und lang durch den Mund aus. Noch zweimal."),
                    new(50, "Atme ein und zähl bis vier. Atme aus und zähl bis acht. Das lange Ausatmen beruhigt."),
                    new(110, "Lass den Atem jetzt von allein laufen. Der Körper wird schwer und sinkt in die Unterlage."),
                };
                const int start = 150;
                var step = (end - 120 - start) / (double)Body.Length;
                cues.AddRange(Body.Select((part, i) => new Cue((int)Math.Round(start + i * step, MidpointRounding.AwayFromZero), $"Wandere mit der Aufmerksamkeit zu {part}. Spür, was da ist, ohne etwas zu ändern.")));
                cues.Add(new(end - 100, "Spür den ganzen Körper, schwer und ruhig. Bleib einfach hier."));
                cues.Add(new(end - 30, "Atme etwas tiefer. Bewege Finger und Zehen. Dreh dich zur Seite, bevor du aufstehst."));
                return cues;
            }

            case "winddown":
                return
                [
                    new(1, "Zyklisches Seufzen. Atme durch die Nase ein, dann noch einmal kurz nachatmen. Dann lang durch den Mund aus."),
                    new(60, "Das Ausatmen ist länger als das Einatmen. Lass es ganz auslaufen."),
                    new(300, "Jetzt lass den Atem frei. Drei Minuten Stille."),
                    new(end - 15, "Gleich kommen die Abendfragen."),
                ];

            default:
                return [];
        }
    }

    /// <summary>Where the breath stands at second t, for the circle: in, after (a short second breath in) or out, with the share done.</summary>
    public static (string Phase, double Share) Breath((double In, double After, double Out) pace, double t)
    {
        var cycle = pace.In + pace.After + pace.Out;
        var x = t % cycle;
        if (x < pace.In)
        {
            return ("in", x / pace.In);
        }

        return pace.After > 0 && x < pace.In + pace.After ? ("after", (x - pace.In) / pace.After) : ("out", (x - pace.In - pace.After) / pace.Out);
    }

    /// <summary>The longest a session of this kind can sensibly last: its longest length plus ten minutes, Wim Hof up to an hour.</summary>
    public static int Longest(RestTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Kind == "wimhof" ? 3600 : (template.Minutes.Max() + 10) * 60;
    }
}
