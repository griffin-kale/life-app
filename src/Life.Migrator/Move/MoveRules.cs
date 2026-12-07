using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Life.Migrator.Move;

/// <summary>A standard of an old challenge: key from the old app, name and how it counts.</summary>
public sealed record OldStandard(string Key, string Name, string Kind);

/// <summary>A life task of an old challenge day.</summary>
public sealed record LifeTask(string Area, string Text, bool Done);

/// <summary>What the old "stand" setting knew about the person's bearings.</summary>
public sealed record BearingValues(string? FocusArea, string? FocusText, string? ValuesText, string? AsideText, string? Derivation);

/// <summary>A self-rating of one life area on one day, already on the new scale.</summary>
public sealed record AreaRating(DateOnly Day, string Area, int Value);

/// <summary>The training plan of the old app, in the new codes.</summary>
public sealed record TrainingPlanValues(DateOnly BlockStart, int SessionsPerWeek, string Volume, string Choice, string Reps, int SessionNumber);

/// <summary>
/// Pure rules for moving the data of the old Life (Next.js, German schema) into the new schema.
/// Every German code becomes its English one; what the new checks would refuse is shortened, snapped or left out.
/// No database here, so the tests check each rule directly.
/// </summary>
public static partial class MoveRules
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static readonly IReadOnlyDictionary<string, string> Areas = new Dictionary<string, string>
    {
        ["geschaeft"] = "work", ["zeit"] = "time", ["sozial"] = "people", ["mental"] = "rest", ["koerper"] = "body", ["geld"] = "money",
    };

    public static readonly IReadOnlyDictionary<string, string> AreaNames = new Dictionary<string, string>
    {
        ["Arbeit"] = "work", ["Zeit"] = "time", ["Menschen"] = "people", ["Ruhe"] = "rest", ["Körper"] = "body", ["Geld"] = "money",
    };

    public static readonly IReadOnlyDictionary<string, string> ItemStatus = new Dictionary<string, string>
    {
        ["neu"] = "new", ["sortiert"] = "sorted", ["erledigt"] = "done",
    };

    public static readonly IReadOnlyDictionary<string, string> ItemTypes = new Dictionary<string, string>
    {
        ["gedanke"] = "thought", ["zitat"] = "quote", ["video"] = "video", ["buch"] = "book", ["link"] = "link",
    };

    public static readonly IReadOnlyDictionary<string, string> Categories = new Dictionary<string, string>
    {
        ["engpass"] = "bottleneck", ["entscheidung"] = "decision", ["aufgabe"] = "task", ["projekt"] = "project",
        ["privat"] = "private", ["notiz"] = "note", ["idee"] = "idea", ["wissen"] = "knowledge",
    };

    public static readonly IReadOnlyDictionary<string, string> WealthKinds = new Dictionary<string, string>
    {
        ["zeit"] = "time", ["sozial"] = "social", ["mental"] = "mental", ["koerper"] = "body", ["geld"] = "money",
    };

    public static readonly IReadOnlyDictionary<string, string> Piles = new Dictionary<string, string>
    {
        ["jetzt"] = "now", ["woche"] = "week", ["delegieren"] = "delegate", ["geparkt"] = "parked", ["streichen"] = "drop",
    };

    public static readonly IReadOnlyDictionary<string, string> Owners = new Dictionary<string, string> { ["ich"] = "me", ["delegieren"] = "delegate" };

    public static readonly IReadOnlyDictionary<string, string> ProjectStatus = new Dictionary<string, string>
    {
        ["aktiv"] = "active", ["geparkt"] = "parked", ["abgegeben"] = "handed_over", ["fertig"] = "done",
    };

    public static readonly IReadOnlyDictionary<string, string> Music = new Dictionary<string, string>
    {
        ["klassik"] = "classic", ["welle"] = "wave", ["rauschen"] = "noise", ["stille"] = "silence",
    };

    public static readonly IReadOnlyDictionary<string, string> FocusRatings = new Dictionary<string, string> { ["zaeh"] = "stuck", ["okay"] = "okay", ["fluss"] = "flow" };

    public static readonly IReadOnlyDictionary<string, string> RoutineKinds = new Dictionary<string, string> { ["kalender"] = "calendar", ["ritual"] = "ritual" };

    public static readonly IReadOnlyDictionary<string, string> RoutineRatings = new Dictionary<string, string> { ["kurs"] = "on_course", ["anpassen"] = "adjust", ["daneben"] = "off" };

    public static readonly IReadOnlyDictionary<string, string> Lifeline = new Dictionary<string, string>
    {
        ["zwanzig"] = "twenty", ["fuenf"] = "five", ["jahr"] = "year", ["saison"] = "season", ["woche"] = "week",
    };

    public static readonly IReadOnlyDictionary<string, string> CheckinKinds = new Dictionary<string, string> { ["morgen"] = "morning", ["abend"] = "evening", ["woche"] = "week" };

    public static readonly IReadOnlyDictionary<string, string> Workouts = new Dictionary<string, string>
    {
        ["kraft"] = "strength", ["zone2"] = "zone2", ["intervall"] = "intervals", ["mobil"] = "mobility", ["sonstiges"] = "other",
    };

    public static readonly IReadOnlyDictionary<string, string> Meals = new Dictionary<string, string>
    {
        ["fruehstueck"] = "breakfast", ["mittag"] = "lunch", ["abend"] = "dinner", ["snack"] = "snack",
    };

    public static readonly IReadOnlyDictionary<string, string> RestKinds = new Dictionary<string, string>
    {
        ["stille"] = "silence", ["atem"] = "breath", ["nsdr"] = "nsdr", ["wimhof"] = "wimhof", ["runter"] = "winddown",
    };

    public static readonly IReadOnlyDictionary<string, string> Pots = new Dictionary<string, string> { ["woche"] = "week", ["spar"] = "savings", ["kind"] = "child" };

    public static readonly IReadOnlyDictionary<string, string> MoneyItems = new Dictionary<string, string> { ["einnahme"] = "income", ["fest"] = "fixed", ["schuld"] = "debt" };

    public static readonly IReadOnlyDictionary<string, string> Circles = new Dictionary<string, string>
    {
        ["familie"] = "family", ["freunde"] = "friends", ["team"] = "team", ["netzwerk"] = "network",
    };

    public static readonly IReadOnlyDictionary<string, string> Contacts = new Dictionary<string, string>
    {
        ["treffen"] = "meet", ["telefon"] = "call", ["nachricht"] = "message", ["eintrag"] = "item",
    };

    public static readonly IReadOnlyDictionary<string, string> Calendars = new Dictionary<string, string> { ["privat"] = "private", ["familie"] = "family", ["arbeit"] = "work" };

    public static readonly IReadOnlyDictionary<string, string> FeedbackKinds = new Dictionary<string, string> { ["fehler"] = "bug", ["verbesserung"] = "improvement", ["idee"] = "idea" };

    public static readonly IReadOnlyDictionary<string, string> FeedbackWeights = new Dictionary<string, string> { ["kaum"] = "minor", ["nervt"] = "annoying", ["blockiert"] = "blocking" };

    public static readonly IReadOnlyDictionary<string, string> FeedbackStatus = new Dictionary<string, string>
    {
        ["neu"] = "new", ["geplant"] = "planned", ["erledigt"] = "done", ["abgelehnt"] = "declined",
    };

    public static readonly IReadOnlyDictionary<string, string> Brakes = new Dictionary<string, string>
    {
        ["Termine"] = "appointments", ["Energie"] = "energy", ["Störungen"] = "interruptions", ["Plan unklar"] = "plan", ["Familie"] = "family", ["Nichts"] = "nothing",
    };

    public static readonly IReadOnlyDictionary<string, string> Drains = new Dictionary<string, string>
    {
        ["Termine"] = "appointments", ["Kunden"] = "customers", ["Team"] = "team", ["Familie"] = "family", ["zu wenig Schlaf"] = "sleep",
        ["Körper"] = "body", ["Grübeln"] = "brooding", ["Bildschirm"] = "screen", ["Nichts"] = "nothing",
    };

    public static readonly IReadOnlyDictionary<string, string> BottleneckChanges = new Dictionary<string, string>
    {
        ["gelöst"] = "solved", ["kleiner geworden"] = "smaller", ["gleich geblieben"] = "same", ["größer geworden"] = "bigger",
    };

    public static readonly IReadOnlyDictionary<string, string> Muscles = new Dictionary<string, string>
    {
        ["beine"] = "legs", ["huefte"] = "hips", ["druecken"] = "push", ["ziehen"] = "pull", ["schulter"] = "shoulders", ["arme"] = "arms", ["rumpf"] = "core",
    };

    public static readonly IReadOnlyDictionary<string, string> Exercises = new Dictionary<string, string>
    {
        ["goblet"] = "goblet", ["goblet-pause"] = "goblet-pause", ["split"] = "split", ["split-kb"] = "split-kb", ["ausfall"] = "lunge",
        ["swing"] = "swing", ["rdl"] = "rdl", ["rdl-pause"] = "rdl-pause", ["trx-curl"] = "trx-curl", ["liegestuetz"] = "pushup",
        ["liegestuetz-fuesse"] = "pushup-feet", ["trx-druecken"] = "trx-press", ["kb-boden"] = "kb-floor", ["trx-rudern"] = "trx-row",
        ["trx-rudern-pause"] = "trx-row-pause", ["kb-rudern"] = "kb-row", ["band-lat"] = "band-lat", ["kb-press"] = "kb-press",
        ["band-seit"] = "band-raise", ["face-pull"] = "face-pull", ["band-curl"] = "band-curl", ["trx-trizeps"] = "trx-triceps",
        ["band-trizeps"] = "band-triceps", ["plank"] = "plank", ["body-saw"] = "body-saw", ["dead-bug"] = "dead-bug", ["suitcase"] = "suitcase",
    };

    private static readonly IReadOnlyDictionary<string, string> Pump = new Dictionary<string, string> { ["wenig"] = "low", ["mittel"] = "medium", ["stark"] = "high" };

    private static readonly IReadOnlyDictionary<string, string> Soreness = new Dictionary<string, string> { ["keiner"] = "none", ["weg"] = "gone", ["noch da"] = "still" };

    private static readonly IReadOnlyDictionary<string, string> Joints = new Dictionary<string, string> { ["gut"] = "fine", ["zieht"] = "pulls", ["schmerzt"] = "hurts" };

    private static readonly IReadOnlyDictionary<string, string> AnswerCodes = new Dictionary<string, string>
    {
        ["erholung"] = "recovery", ["tag"] = "day", ["who1"] = "who1", ["who2"] = "who2", ["who3"] = "who3", ["who4"] = "who4", ["who5"] = "who5",
        ["zeit"] = "time", ["sozial"] = "people", ["mental"] = "rest", ["koerper"] = "body", ["geld"] = "money",
    };

    private static readonly IReadOnlyDictionary<string, string> AssessmentCodes = new Dictionary<string, string>
    {
        ["zeit"] = "time", ["sozial"] = "people", ["mental"] = "rest", ["koerper"] = "body", ["geld"] = "money",
        ["werte"] = "values", ["jahr"] = "year", ["quartal"] = "season", ["weglassen"] = "aside",
        ["messen"] = "measure", ["weg"] = "path", ["zeitfresser"] = "eaters", ["zwei"] = "two",
    };

    private static readonly IReadOnlyDictionary<string, string> SuggestionKinds = new Dictionary<string, string>
    {
        ["fokus"] = "focus", ["werte"] = "values", ["jahr"] = "year", ["quartal"] = "season", ["weglassen"] = "aside", ["engpass"] = "bottleneck", ["wochenziel"] = "week",
    };

    private static readonly IReadOnlyDictionary<string, int> StartVolume = new Dictionary<string, int>
    {
        ["legs"] = 2, ["hips"] = 2, ["push"] = 2, ["pull"] = 2, ["shoulders"] = 1, ["arms"] = 1, ["core"] = 2,
    };

    /// <summary>The standards of the first challenge. They count for every old challenge that has no list of its own.</summary>
    public static readonly IReadOnlyList<OldStandard> FirstStandards =
    [
        new("content", "Content", "check"), new("shop", "Shop", "focus"), new("mail", "Mail und Briefe", "focus"),
        new("foerderung", "Förderung", "focus"), new("plattform", "Plattform", "focus"), new("admin", "Admin und System", "focus"),
    ];

    /// <summary>The value of a code in the new schema, or null when the old app had no such code.</summary>
    public static string? Code(IReadOnlyDictionary<string, string> codes, string? old)
    {
        ArgumentNullException.ThrowIfNull(codes);
        return old is not null && codes.TryGetValue(old, out var code) ? code : null;
    }

    /// <summary>Text cut to the new limit, white space at the ends removed. Null when nothing is left.</summary>
    public static string? Clip(string? text, int max)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= max ? trimmed : trimmed[..max].TrimEnd();
    }

    /// <summary>Text that must be between min and max characters: cut at max, null when shorter than min.</summary>
    public static string? Between(string? text, int min, int max) => Clip(text, max) is { } clipped && clipped.Length >= min ? clipped : null;

    /// <summary>The allowed value closest to the old one; on a tie the smaller.</summary>
    public static int Snap(int value, IReadOnlyList<int> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        return allowed.OrderBy(a => Math.Abs(a - value)).ThenBy(a => a).First();
    }

    /// <summary>The old scale 1 to 10 on the five steps of the compass: 1–2 → 2, 3–4 → 4, 5–6 → 6, 7–8 → 8, 9–10 → 10.</summary>
    public static int? Scale(int? value) => value switch
    {
        null or < 1 or > 10 => null,
        <= 2 => 2,
        <= 4 => 4,
        <= 6 => 6,
        <= 8 => 8,
        _ => 10,
    };

    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>
    /// Answers of an old check-in in the new codes: numbers stay numbers, chosen options become codes, the good things stay text.
    /// The plan for tomorrow and the notes have no place in the new check-in and fall away. Null when a required answer is missing.
    /// </summary>
    public static JsonObject? CheckinAnswers(string kind, JsonObject old)
    {
        ArgumentNullException.ThrowIfNull(old);
        var answers = new JsonObject();
        foreach (var (oldCode, code) in AnswerCodes)
        {
            if (Number(old[oldCode]?["wert"]) is { } value)
            {
                answers[code] = value;
            }
        }

        switch (kind)
        {
            case "morning":
                return answers["recovery"] is not null ? new JsonObject { ["recovery"] = answers["recovery"]!.GetValue<int>() } : null;
            case "evening":
                if (answers["day"] is null)
                {
                    return null;
                }

                var evening = new JsonObject { ["day"] = answers["day"]!.GetValue<int>() };
                var drains = Strings(old["kraft"]?["auswahl"]).Select(d => Code(Drains, d)).OfType<string>().Distinct().ToList();
                if (drains.Count > 0)
                {
                    evening["drains"] = new JsonArray([.. drains.Select(d => (JsonNode)d)]);
                }

                if (Clip(Text(old["gut"]?["text"]), 1500) is { } good)
                {
                    evening["good"] = good;
                }

                return evening;
            case "week":
                var week = new JsonObject();
                foreach (var code in new[] { "who1", "who2", "who3", "who4", "who5", "time", "people", "rest", "body", "money" })
                {
                    if (answers[code] is { } value)
                    {
                        week[code] = value.GetValue<int>();
                    }
                }

                if (Strings(old["engpass"]?["auswahl"]).Select(b => Code(BottleneckChanges, b)).OfType<string>().FirstOrDefault() is { } change)
                {
                    week["bottleneck"] = change;
                }

                return week.Count > 0 ? week : null;
            default:
                return null;
        }
    }

    /// <summary>Answers of one stage of the old location assessment: ratings on the new scale, choices and the person's words.</summary>
    public static JsonObject AssessmentAnswers(JsonObject old)
    {
        ArgumentNullException.ThrowIfNull(old);
        var answers = new JsonObject();
        foreach (var (oldCode, code) in AssessmentCodes)
        {
            if (old[oldCode] is not JsonObject answer)
            {
                continue;
            }

            var converted = new JsonObject();
            if (Scale(Number(answer["wert"])) is { } value)
            {
                converted["value"] = value;
            }

            var choice = Strings(answer["auswahl"]).ToList();
            if (choice.Count > 0)
            {
                converted["choice"] = new JsonArray([.. choice.Select(c => (JsonNode)c)]);
            }

            if (Clip(string.Join(' ', new[] { Text(answer["text"]), Text(answer["notiz"]) }.Where(t => !string.IsNullOrWhiteSpace(t))), 3000) is { } text)
            {
                converted["text"] = text;
            }

            if (converted.Count > 0)
            {
                answers[code] = converted;
            }
        }

        return answers;
    }

    /// <summary>Claude's old evaluation: summary and suggestions in the new kinds. Evaluated when there was a summary or a suggestion.</summary>
    public static (string? Summary, JsonArray Suggestions, bool Evaluated) Evaluation(JsonObject? old)
    {
        var summary = Clip(Text(old?["zusammenfassung"]), 600);
        var suggestions = new JsonArray();
        foreach (var node in old?["vorschlaege"] as JsonArray ?? [])
        {
            if (node is not JsonObject suggestion || Code(SuggestionKinds, Text(suggestion["art"])) is not { } kind || Clip(Text(suggestion["text"]), 300) is not { } text)
            {
                continue;
            }

            suggestions.Add(new JsonObject
            {
                ["kind"] = kind,
                ["text"] = text,
                ["area"] = Code(Areas, Text(suggestion["bereich"])),
                ["derivation"] = Clip(Text(suggestion["herleitung"]), 500),
            });
            if (suggestions.Count == 6)
            {
                break;
            }
        }

        return (summary, suggestions, summary is not null || suggestions.Count > 0);
    }

    /// <summary>The bearings from the old "stand" setting. A work focus does not exist in the new app and falls away.</summary>
    public static BearingValues Bearings(JsonObject stand)
    {
        ArgumentNullException.ThrowIfNull(stand);
        var focusArea = Code(Areas, Text(stand["fokus"]?["bereich"]));
        if (focusArea == "work")
        {
            focusArea = null;
        }

        return new BearingValues(
            focusArea,
            focusArea is null ? null : Clip(Text(stand["fokus"]?["text"]), 300),
            Clip(Text(stand["werte"]), 300),
            Clip(Text(stand["weglassen"]), 300),
            Clip(Text(stand["herleitung"]), 500));
    }

    /// <summary>Every self-rating the old "stand" setting kept: the baseline and its history, on the new scale.</summary>
    public static IReadOnlyList<AreaRating> Ratings(JsonObject stand)
    {
        ArgumentNullException.ThrowIfNull(stand);
        var ratings = new List<AreaRating>();
        var entries = (stand["verlauf"] as JsonArray ?? []).Append(stand["baseline"]);
        foreach (var entry in entries.OfType<JsonObject>())
        {
            if (!DateOnly.TryParseExact(Text(entry["tag"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || entry["werte"] is not JsonObject values)
            {
                continue;
            }

            foreach (var (oldArea, value) in values)
            {
                if (Code(Areas, oldArea) is { } area && area != "work" && Scale(Number(value)) is { } scaled)
                {
                    ratings.Add(new AreaRating(day, area, scaled));
                }
            }
        }

        return [.. ratings.GroupBy(r => (r.Day, r.Area)).Select(g => g.Last()).OrderBy(r => r.Day)];
    }

    /// <summary>The bottleneck from the old context: the line "Engpass: Bereich: Text". Null when there is none.</summary>
    public static (string Area, string? Text)? Bottleneck(string? context)
    {
        var line = (context ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Engpass:", StringComparison.OrdinalIgnoreCase));
        if (line is null)
        {
            return null;
        }

        var rest = line["Engpass:".Length..].Trim();
        foreach (var (name, area) in AreaNames)
        {
            if (rest.Equals(name, StringComparison.Ordinal))
            {
                return (area, null);
            }

            if (rest.StartsWith(name + ":", StringComparison.Ordinal))
            {
                return (area, Clip(rest[(name.Length + 1)..], 140));
            }
        }

        return Clip(rest, 140) is { } text ? ("work", text) : null;
    }

    /// <summary>Names from an old list: "Person: …", "Firma: …", "Ort: …", or a team line "Name: what for" where only the name counts.</summary>
    public static IReadOnlyList<(string Name, string Kind)> Names(string? text)
    {
        var names = new List<(string Name, string Kind)>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = LeadingMarks().Replace(raw, "").Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var tagged = TaggedName().Match(line);
            var (name, kind) = tagged.Success
                ? (tagged.Groups[2].Value.Trim(), tagged.Groups[1].Value.ToUpperInvariant() switch { "FIRMA" => "company", "ORT" => "place", _ => "person" })
                : (line.Split(':')[0].Trim(), "person");
            if (Between(name, 2, 80) is { } clean && !names.Any(n => n.Name.Equals(clean, StringComparison.OrdinalIgnoreCase)))
            {
                names.Add((clean, kind));
            }
        }

        return names;
    }

    /// <summary>The life tasks of an old challenge day. Areas in the new codes; texts outside 5 to 90 characters fall away.</summary>
    public static IReadOnlyList<LifeTask> LifeTasks(JsonNode? old)
    {
        var tasks = new List<LifeTask>();
        foreach (var node in old as JsonArray ?? [])
        {
            if (node is JsonObject task && Code(Areas, Text(task["konto"])) is { } area && area != "work" && Between(Text(task["text"]), 5, 90) is { } text
                && tasks.All(t => t.Area != area))
            {
                tasks.Add(new LifeTask(area, text, task["erledigt"]?.GetValueKind() == JsonValueKind.True));
            }
        }

        return tasks;
    }

    /// <summary>The standards of an old challenge. Without a list of its own the old app used the standards of the first challenge.</summary>
    public static IReadOnlyList<OldStandard> Standards(JsonNode? old)
    {
        var standards = new List<OldStandard>();
        foreach (var (node, index) in (old as JsonArray ?? []).Select((n, i) => (n, i)))
        {
            if (node is not JsonObject standard)
            {
                continue;
            }

            var key = Text(standard["key"]) is { Length: > 0 } k ? k : $"s{index + 1}";
            var name = Between(Text(standard["name"]), 2, 24);
            if (name is not null && standards.All(s => s.Key != key && !s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                standards.Add(new OldStandard(key, name, Text(standard["art"]) == "haken" ? "check" : "focus"));
            }
        }

        return standards.Count > 0 ? standards : FirstStandards;
    }

    /// <summary>A mark of the new app from an old count: half (1) or full (2). Null for nothing.</summary>
    public static short? Mark(int count) => count switch
    {
        <= 0 => null,
        1 => 1,
        _ => 2,
    };

    /// <summary>The sets of an old workout as the new results: exercise code and repetitions.</summary>
    public static string? Sets(JsonNode? old)
    {
        if (old is not JsonArray sets)
        {
            return null;
        }

        var results = new JsonArray();
        foreach (var set in sets.OfType<JsonObject>())
        {
            if (Code(Exercises, Text(set["uebung"])) is { } exercise && set["wdh"] is JsonArray reps)
            {
                var numbers = reps.Select(Number).OfType<int>().Where(n => n is >= 0 and <= 1000).ToList();
                results.Add(new JsonObject { ["exercise"] = exercise, ["reps"] = new JsonArray([.. numbers.Select(n => (JsonNode)n)]) });
            }
        }

        return results.ToJsonString(Web);
    }

    /// <summary>The muscle feedback of an old workout in the new codes.</summary>
    public static string? Feedback(JsonNode? old)
    {
        if (old is not JsonObject feedback)
        {
            return null;
        }

        var converted = new JsonObject();
        foreach (var (oldMuscle, node) in feedback)
        {
            if (Code(Muscles, oldMuscle) is not { } muscle || node is not JsonObject said)
            {
                continue;
            }

            converted[muscle] = new JsonObject
            {
                ["pump"] = Code(Pump, Text(said["pump"])),
                ["soreness"] = Code(Soreness, Text(said["kater"])),
                ["joints"] = Code(Joints, Text(said["gelenke"])),
            };
        }

        return converted.ToJsonString(Web);
    }

    /// <summary>The old training state as the new plan. Null when the block start or the sessions per week do not fit.</summary>
    public static TrainingPlanValues? TrainingPlan(JsonObject old)
    {
        ArgumentNullException.ThrowIfNull(old);
        if (!DateOnly.TryParseExact(Text(old["blockStart"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
        {
            return null;
        }

        var volume = new Dictionary<string, int>();
        foreach (var (oldMuscle, node) in old["volumen"] as JsonObject ?? [])
        {
            if (Code(Muscles, oldMuscle) is { } muscle && Number(node) is { } sets)
            {
                volume[muscle] = Math.Clamp(sets, 1, 5);
            }
        }

        foreach (var (muscle, sets) in StartVolume)
        {
            volume.TryAdd(muscle, sets);
        }

        var choice = new Dictionary<string, string[]>();
        foreach (var (oldMuscle, node) in old["wahl"] as JsonObject ?? [])
        {
            var exercises = Strings(node).Select(e => Code(Exercises, e)).OfType<string>().ToArray();
            if (Code(Muscles, oldMuscle) is { } muscle && exercises.Length == 2)
            {
                choice[muscle] = exercises;
            }
        }

        var reps = new Dictionary<string, int>();
        foreach (var (oldExercise, node) in old["wdh"] as JsonObject ?? [])
        {
            if (Code(Exercises, oldExercise) is { } exercise && Number(node) is { } count and >= 0 and <= 1000)
            {
                reps[exercise] = count;
            }
        }

        return new TrainingPlanValues(
            Monday(start),
            Math.Clamp(Number(old["einheitenSoll"]) ?? 3, 2, 4),
            JsonSerializer.Serialize(volume, Web),
            JsonSerializer.Serialize(choice, Web),
            JsonSerializer.Serialize(reps, Web),
            Math.Max(0, Number(old["einheitNr"]) ?? 0));
    }

    /// <summary>Old milestones: code and the day it was reached. Unknown codes and broken days fall away.</summary>
    public static IReadOnlyList<(string Code, DateOnly Day)> Milestones(JsonObject old)
    {
        ArgumentNullException.ThrowIfNull(old);
        return
        [
            .. old.Select(p => (Code: p.Key, Day: Text(p.Value)))
                .Where(p => MilestoneCode().IsMatch(p.Code) && DateOnly.TryParseExact(p.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                .Select(p => (p.Code, DateOnly.ParseExact(p.Day!, "yyyy-MM-dd", CultureInfo.InvariantCulture))),
        ];
    }

    /// <summary>Whole numbers from JSON, whatever form the old app stored them in.</summary>
    public static int? Number(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.Number when decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number == decimal.Truncate(number)
                && number is >= int.MinValue and <= int.MaxValue => (int)number,
            JsonValueKind.String when int.TryParse(value.GetValue<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    public static string? Text(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static IEnumerable<string> Strings(JsonNode? node) => (node as JsonArray ?? []).Select(Text).OfType<string>();

    [GeneratedRegex(@"^[-•*\s]+")]
    private static partial Regex LeadingMarks();

    [GeneratedRegex(@"^(person|firma|ort)\s*:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TaggedName();

    [GeneratedRegex("^[a-z0-9]{2,20}$")]
    private static partial Regex MilestoneCode();
}
