using System.Globalization;
using System.Text.Json.Nodes;
using Life.Web.Compass;
using Life.Web.Projects;

namespace Life.Web.Bearings;

public sealed record BearingQuestion(string Code, string Text, string Kind, string Help = "", IReadOnlyList<string>? Options = null, int Max = 0);

public sealed record Stage(int Number, string Title, string Lead, IReadOnlyList<BearingQuestion> Questions);

/// <summary>One suggestion of Claude's. Kind decides where it lands when the person takes it over.</summary>
public sealed record BearingSuggestion(string Kind, string Text, string? Area = null, string? Derivation = null);

public sealed record Evaluation(string Summary, IReadOnlyList<BearingSuggestion> Suggestions);

/// <summary>
/// The big location assessment: three stages, one question per field, answers by tapping and in the person's own words.
/// Claude summarises and suggests; only what the person takes over counts. The self-ratings of stage one stay in Life and never go to Claude.
/// Pure, without a database.
/// </summary>
public static class BearingRules
{
    public const int MaxText = 3000;
    public const int MaxSummary = 600;
    public const int MaxSuggestion = 300;
    public const int MaxDerivation = 500;
    public const int MaxSuggestions = 6;

    private const string Speak = "Gern frei erzählt, das Mikrofon der Tastatur schreibt mit.";

    public static readonly IReadOnlyList<string> ValueOptions =
        ["Familie", "Freiheit", "Wirkung", "Gesundheit", "Wachstum", "Verlässlichkeit", "Mut", "Gemeinschaft", "Wertschätzung", "Ruhe", "Abenteuer", "Sicherheit"];

    public static readonly IReadOnlyList<string> TimeEaters =
        ["Mails", "Termine ohne Ergebnis", "Operatives", "Abstimmung im Team", "Neue Ideen", "Bildschirm", "Verwaltung und Buchhaltung"];

    private static readonly Dictionary<string, string> RatingFollowUp = new()
    {
        ["time"] = "Was müsste passieren, damit es eine Stufe mehr ist?",
        ["people"] = "Mit wem fehlt dir gerade echte Zeit?",
        ["rest"] = "Was müsste passieren, damit es eine Stufe mehr ist?",
        ["body"] = "Was hält dich gerade davon ab, dich besser zu fühlen?",
        ["money"] = "Was macht dir beim Geld gerade Sorgen, was gibt dir Ruhe?",
    };

    public static readonly IReadOnlyList<Stage> Stages =
    [
        new(1, "Wo du stehst", "Pro Lebensbereich eine Einschätzung und der Grund dahinter.",
            [.. CompassRules.LifeAreas.Select(a => new BearingQuestion(a.Code, a.Question, "rating", RatingFollowUp[a.Code]))]),
        new(2, "Wohin", "Werte, ein Jahr von heute und die nächsten zwölf Wochen.",
        [
            new("values", "Welche drei Werte sollen deine Entscheidungen leiten?", "choice", "Warum gerade diese drei?", ValueOptions, 3),
            new("year", "Es ist ein Jahr später und es lief richtig gut. Was ist anders?", "text", "Privat und bei der Arbeit. Erzähl, was du siehst, wer dabei ist, wie sich ein normaler Dienstag anfühlt."),
            new("season", "Was soll in den nächsten zwölf Wochen auf jeden Fall passieren?", "text", "Nenn ruhig Zahlen. Drei Dinge reichen."),
            new("aside", "Was lässt du in dieser Zeit bewusst liegen?", "text", "Projekte, Ideen, Verpflichtungen."),
        ]),
        new(3, "Was dich bremst", "Mit Claude den Engpass herleiten.",
        [
            new("measure", "Woran merkst du, ob es bei der Arbeit läuft?", "text", "Eine Zahl hilft: Umsatz im Monat, Gespräche, Aufträge."),
            new("path", "Erzähl den Weg vom ersten Kontakt bis zum bezahlten Auftrag. Wo stockt es?", "text", "Von „jemand hört von uns“ bis „das Geld ist da“. Wo staut es sich, wo wartest du?"),
            new("eaters", "Was frisst deine Zeit, ohne aufs Ziel einzuzahlen?", "choice", "Ein Beispiel aus der letzten Woche", TimeEaters),
            new("two", "Du dürftest nur noch zwei Stunden am Tag arbeiten. Was machst du in diesen zwei Stunden?", "text"),
        ]),
    ];

    /// <summary>Which kinds of suggestion each stage may bring.</summary>
    public static readonly IReadOnlyDictionary<int, IReadOnlyList<string>> Allowed = new Dictionary<int, IReadOnlyList<string>>
    {
        [1] = ["focus"],
        [2] = ["values", "year", "season", "aside"],
        [3] = ["bottleneck", "week", "season", "aside"],
    };

    public static readonly IReadOnlyDictionary<string, string> KindNames = new Dictionary<string, string>
    {
        ["focus"] = "Persönlicher Fokus",
        ["values"] = "Werte",
        ["year"] = "Dieses Jahr",
        ["season"] = "Ziel der Saison",
        ["aside"] = "Bewusst liegen lassen",
        ["bottleneck"] = "Engpass",
        ["week"] = "Diese Woche",
    };

    public static string SpeakHint => Speak;

    public static Stage? Find(int number) => Stages.FirstOrDefault(s => s.Number == number);

    /// <summary>
    /// Checks the answers of a stage from a form. Unknown fields and options fall away, texts are shortened.
    /// Null when stage one is missing a rating; every rating must be on the compass scale.
    /// </summary>
    public static JsonObject? CheckAnswers(int number, IReadOnlyDictionary<string, IReadOnlyList<string>> form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (Find(number) is not { } stage)
        {
            return null;
        }

        var answers = new JsonObject();
        foreach (var question in stage.Questions)
        {
            var answer = new JsonObject();
            if (question.Kind == "rating")
            {
                if (!int.TryParse(First(form, question.Code), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || !CompassRules.IsScaleValue(value))
                {
                    return null;
                }

                answer["value"] = value;
            }

            if (question.Kind == "choice" && form.TryGetValue(question.Code, out var picked))
            {
                var chosen = question.Options!.Where(picked.Contains).Take(question.Max > 0 ? question.Max : question.Options!.Count).ToList();
                if (chosen.Count > 0)
                {
                    answer["choice"] = new JsonArray([.. chosen.Select(c => (JsonNode)c)]);
                }
            }

            if (CleanText(First(form, question.Code + "_text"), MaxText) is { Length: > 0 } text)
            {
                answer["text"] = text;
            }

            if (answer.Count > 0)
            {
                answers[question.Code] = answer;
            }
        }

        return answers;
    }

    /// <summary>The self-ratings of stage one as area code and value. They stay in Life.</summary>
    public static IReadOnlyDictionary<string, int> Ratings(JsonObject answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        return CompassRules.LifeAreas.Where(a => answers[a.Code]?["value"] is JsonValue).ToDictionary(a => a.Code, a => answers[a.Code]!["value"]!.GetValue<int>());
    }

    /// <summary>
    /// The answers as lines for the prompt: question and the person's words. Ratings are left out on purpose;
    /// Claude learns how the person sees an area only from what they wrote.
    /// </summary>
    public static IReadOnlyList<string> AnswerLines(int number, JsonObject answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var stage = Find(number) ?? throw new ArgumentOutOfRangeException(nameof(number));
        var lines = new List<string>();
        foreach (var question in stage.Questions)
        {
            if (answers[question.Code] is not JsonObject answer)
            {
                continue;
            }

            var parts = new List<string>();
            if (answer["choice"] is JsonArray choice)
            {
                parts.Add(string.Join(", ", choice.Select(c => c!.GetValue<string>())));
            }

            if (answer["text"] is JsonValue text)
            {
                parts.Add(text.GetValue<string>());
            }

            if (parts.Count > 0)
            {
                var label = question.Kind == "rating" ? $"{ProjectRules.AreaName(question.Code)} ({question.Help})" : question.Text;
                lines.Add($"{label}: {string.Join(" | ", parts)}");
            }
        }

        return lines;
    }

    public static string Instruction(int number) => number switch
    {
        1 => "Fasse in 2 bis 3 Sätzen zusammen, wo der Mensch steht, mit seinen Worten. Schlage genau einen persönlichen Fokus vor (kind \"focus\", area eins von body, rest, people, money, time): den Lebensbereich, in dem ein kleiner Schritt am meisten bewirkt, mit einem Satz warum und dem kleinsten nächsten Schritt.",
        2 => "Fasse in 2 bis 3 Sätzen zusammen, wohin der Mensch will. Schlage vor: \"values\" (die drei Werte mit je einem Halbsatz, was sie für ihn heißen), \"year\" (sein Bild in einem Jahr in höchstens zwei Sätzen), bis zu drei \"season\"-Ziele (je area eins von work, body, rest, people, money, time; konkret und prüfbar, mit Zahl, wenn er eine genannt hat) und \"aside\" (was er bewusst liegen lässt, in einem Satz).",
        3 => "Leite mit dem Menschen den Engpass seiner Arbeit her, nach der Engpasstheorie: Ziel in Zahlen, dann die Kette vom ersten Kontakt bis zum bezahlten Auftrag, dann die Stelle, an der sich am meisten staut. Fasse in 2 bis 3 Sätzen zusammen. Schlage vor: genau einen \"bottleneck\" (area work, ein Satz mit Zahl, wenn möglich; dazu \"derivation\": 2 bis 3 Sätze, warum genau diese Stelle), ein \"week\"-Ziel für diese Woche, das am Engpass ansetzt, und wenn es passt ein \"season\"-Ziel oder \"aside\".",
        _ => throw new ArgumentOutOfRangeException(nameof(number)),
    };

    /// <summary>The prompt of a stage. It carries what the person already set and their words, never a date and never a rating.</summary>
    public static string Prompt(int number, IReadOnlyList<string> context, IReadOnlyList<string> answerLines)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(answerLines);
        var stage = Find(number) ?? throw new ArgumentOutOfRangeException(nameof(number));
        return string.Join("\n\n",
        [
            string.Create(CultureInfo.InvariantCulture, $"STANDORT ETAPPE {number}"),
            "Du bist ein erfahrener Coach. Der Mensch hat gerade frei erzählt, oft diktiert. Hör genau hin, nimm seine Worte auf und erfinde nichts dazu.",
            "Schreibregeln: Du-Form, Deutsch, aktive Sätze mit konkretem Subjekt, keine Floskeln, keine rhetorischen Fragen, keine Konstruktion „nicht X, sondern Y“, keine Diagnosen.",
            $"Etappe {number.ToString(CultureInfo.InvariantCulture)}: {stage.Title}.",
            .. context.Count > 0 ? ["Was er schon festgelegt hat:\n" + string.Join("\n", context)] : Array.Empty<string>(),
            "Seine Antworten:\n" + (answerLines.Count > 0 ? string.Join("\n", answerLines) : "(keine freien Antworten)"),
            Instruction(number),
            "Antworte nur mit JSON: {\"summary\": string (höchstens 400 Zeichen), \"suggestions\": [{\"kind\": string, \"text\": string (höchstens 200 Zeichen), \"area\"?: string, \"derivation\"?: string}]}",
        ]);
    }

    /// <summary>
    /// Claude's answer is unsafe input: only kinds allowed for the stage, known areas, short texts without markup or open placeholders, at most six.
    /// Focus needs one of the five life areas; season needs an area; the bottleneck lands on work.
    /// </summary>
    public static Evaluation CheckEvaluation(int number, JsonObject? answer)
    {
        var summary = Usable(answer?["summary"], MaxSummary) ?? "";
        var allowed = Allowed.GetValueOrDefault(number) ?? [];
        var suggestions = new List<BearingSuggestion>();
        foreach (var node in answer?["suggestions"] as JsonArray ?? [])
        {
            if (node is not JsonObject item || Usable(item["kind"], 20) is not { } kind || !allowed.Contains(kind) || Usable(item["text"], MaxSuggestion) is not { Length: >= 3 } text)
            {
                continue;
            }

            var area = Usable(item["area"], 10);
            area = kind switch
            {
                "focus" => CompassRules.LifeAreas.Any(a => a.Code == area) ? area : null,
                "season" => ProjectRules.Areas.Any(a => a.Code == area) ? area : null,
                "bottleneck" => "work",
                _ => null,
            };
            if (kind is "focus" or "season" && area is null)
            {
                continue;
            }

            var derivation = kind == "bottleneck" ? Usable(item["derivation"], MaxDerivation) : null;
            suggestions.Add(new BearingSuggestion(kind, text, area, derivation));
            if (suggestions.Count >= MaxSuggestions)
            {
                break;
            }
        }

        return new Evaluation(summary, suggestions);
    }

    /// <summary>Which stage is next: the first one never done, null when all three are.</summary>
    public static int? NextStage(IReadOnlySet<int> done) => Stages.Select(s => (int?)s.Number).FirstOrDefault(n => !done.Contains(n!.Value));

    private static string? Usable(JsonNode? node, int max)
        => node is JsonValue value && value.TryGetValue<string>(out var raw) && ProjectRules.Clean(raw, max) is { Length: > 0 } text && text.IndexOfAny(['<', '>', '{', '}', '[', ']']) < 0 ? text : null;

    private static string CleanText(string? input, int max)
    {
        var lines = (input ?? "").Split('\n').Select(line => ProjectRules.Clean(line, max)).Where(line => line.Length > 0);
        var text = string.Join("\n", lines);
        return text.Length > max ? text[..max] : text;
    }

    private static string? First(IReadOnlyDictionary<string, IReadOnlyList<string>> form, string key) => form.TryGetValue(key, out var values) && values.Count > 0 ? values[0] : null;
}
