using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Life.Web.Money;

namespace Life.Web.Coach;

/// <summary>What the coach may change in Life. Claude proposes, Life checks it against fixed lists and does it itself.</summary>
public abstract record CoachAction;

public sealed record Remember(string Text) : CoachAction;

public sealed record Forget(int Number) : CoachAction;

public sealed record Capture(string Text) : CoachAction;

public sealed record WeekGoal(string Text) : CoachAction;

public sealed record ParkProject(string Name) : CoachAction;

public sealed record ActivateProject(string Name) : CoachAction;

public sealed record SavingsTarget(string Pot, long Cents) : CoachAction;

public sealed record Reserve(long Cents) : CoachAction;

public sealed record SavingsRate(long Cents) : CoachAction;

/// <summary>Goals for the next season, at most one per area. They wait on the season page; the person chooses there.</summary>
public sealed record SeasonIdeas(IReadOnlyList<(string Area, string Title)> Ideas) : CoachAction
{
    public bool Equals(SeasonIdeas? other) => other is not null && Ideas.SequenceEqual(other.Ideas);

    public override int GetHashCode() => Ideas.Count;
}

/// <summary>A proposal that cannot be done. The sentence is ours, never Claude's.</summary>
public sealed record Refused(string Message) : CoachAction;

/// <summary>What the check needs: how many notes there are, the projects with status, the savings pots and the amounts masked in the person's message.</summary>
public sealed record ActionContext(int Notes, IReadOnlyList<(string Name, string Status)> Projects, IReadOnlyList<string> SavingsPots, IReadOnlyDictionary<string, string> Amounts, bool SeasonRunning = false);

/// <summary>What Life found as patterns, for at most three lines.</summary>
public sealed record PatternInput(int NewIdeas, IReadOnlyList<string> Stalled, IReadOnlyList<string> Pushed, IReadOnlyList<(int Estimated, int Actual)> Estimates, int? RunningMinutes);

/// <summary>
/// Fixed rules of the coach (Life 0.40, Peter 26.10. and 31.10.2026). Warnings and patterns are computed here and always reach the screen,
/// even when Claude is down. Health values and amounts never go to Claude raw: the body goes as counts and words, money as counts,
/// amounts the person types become placeholders. Pure, without a database, so tests check it directly.
/// </summary>
public static partial class CoachRules
{
    public const int MaxNotes = 60;
    public const int MaxNoteLength = 200;
    public const int MaxActions = 3;
    public const int StallDays = 10;
    public const int EightyPercent = 80;
    public const int LongFocusMinutes = 120;
    public const int BottleneckDays = 3;
    public const int MaxMessage = 1000;
    public const int MaxExpertMessage = 4000;
    private const long MaxCents = 1_000_000_000;

    [GeneratedRegex(@"[\u0000-\u001f\u007f]")]
    private static partial Regex Control();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    // "20.000 €", "450 Euro", "12,50 EUR" and "€ 300". The number alone becomes the placeholder's value.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(\d{1,3}(?:\.\d{3})+|\d+)(,\d{1,2})?\s?(?:€|Euro|EUR|Eur)(?![\p{L}])|€\s?(\d{1,3}(?:\.\d{3})+|\d+)(,\d{1,2})?(?![\p{N}])")]
    private static partial Regex Amount();

    [GeneratedRegex(@"^\[Betrag \d+\]$")]
    private static partial Regex AmountPlaceholder();

    [GeneratedRegex(@"(?<!\p{L})(soll ich|sollte ich|entscheid|abwäg|ob ich|was meinst du|was würdest du|prior|wichtigst|woche planen|plan für|strategie|überfordert|überlastet|zu viel|stress|angst|sorge|kündig|investier|kaufen oder|zusagen|absagen)", RegexOptions.IgnoreCase)]
    private static partial Regex Decisive();

    /// <summary>Text from Claude: no control characters, spaces collapsed, cut to length.</summary>
    public static string Clean(string? raw, int max)
    {
        var text = raw is null ? "" : Space().Replace(Control().Replace(raw, " "), " ").Trim();
        return text.Length > max ? text[..max].TrimEnd() : text;
    }

    /// <summary>Amounts with a currency become [Betrag 1], [Betrag 2]. Claude never sees the number; an action names the placeholder.</summary>
    public static (string Masked, IReadOnlyDictionary<string, string> Amounts) MaskAmounts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var amounts = new Dictionary<string, string>(StringComparer.Ordinal);
        var masked = Amount().Replace(text, m =>
        {
            var number = m.Groups[1].Success ? m.Groups[1].Value + m.Groups[2].Value : m.Groups[3].Value + m.Groups[4].Value;
            var placeholder = string.Create(CultureInfo.InvariantCulture, $"[Betrag {amounts.Count + 1}]");
            amounts[placeholder] = number;
            return placeholder;
        });
        return (masked, amounts);
    }

    /// <summary>Puts the amounts back into Claude's answer, so the person reads their own numbers.</summary>
    public static string RestoreAmounts(string text, IReadOnlyDictionary<string, string> amounts)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(amounts);
        return amounts.Aggregate(text, (current, pair) => current.Replace(pair.Key, pair.Value + " €", StringComparison.Ordinal));
    }

    /// <summary>When the coach gets the strongest model: decisions, planning, overload and long messages.</summary>
    public static bool IsDecisive(string message) => message.Length >= 280 || Decisive().IsMatch(message);

    public static string Actions { get; } = string.Join('\n',
        "Du kannst in Life diese Dinge ändern, und nur über das Feld \"aktionen\" (Liste, höchstens drei, sonst leer):",
        "- {\"art\": \"merken\", \"text\": ein Satz} – dir etwas Festes über Peter merken, das über heute hinaus gilt: Vorlieben, Entscheidungen, Rahmen. Merk es dir, sobald er so etwas sagt. Keine Stimmungen von heute, keine Passwörter, keine Kontonummern, keine Gesundheitswerte.",
        "- {\"art\": \"vergessen\", \"nr\": Nummer aus deinem Merkzettel} – einen Punkt streichen, wenn Peter es sagt oder der Punkt nicht mehr stimmt",
        "- {\"art\": \"festhalten\", \"text\": Text} – eine Aufgabe oder einen Gedanken auf Peters Heute-Liste setzen, wenn er dich darum bittet",
        "- {\"art\": \"wochenziel\", \"text\": ein Satz} – das Wochenziel setzen, wenn Peter es nennt oder deinem Vorschlag zustimmt",
        "- {\"art\": \"projekt_parken\", \"name\": Name genau aus der Liste der aktiven Projekte}",
        "- {\"art\": \"projekt_aktivieren\", \"name\": Name eines geparkten Projekts} – geht nur, wenn weniger als drei aktiv sind",
        "- {\"art\": \"saison_vorschlag\", \"ziele\": [{\"bereich\": \"work\"|\"body\"|\"rest\"|\"people\"|\"money\"|\"time\", \"text\": Ziel in höchstens 8 Wörtern}]} – Ziele für die nächste Saison vorschlagen, höchstens eins pro Bereich, nur wenn keine Saison läuft und Peter darüber spricht. Life legt sie auf die Saison-Seite, Peter wählt dort selbst.",
        "- {\"art\": \"sparziel_ziel\", \"ziel\": Name genau aus der Liste der Sparziele, \"betrag\": Platzhalter wie \"[Betrag 1]\"}",
        "- {\"art\": \"ruecklage\", \"betrag\": Platzhalter} – den Stand der Rücklage setzen",
        "- {\"art\": \"sparrate\", \"betrag\": Platzhalter} – die Sparrate pro Monat setzen",
        "Beträge siehst du nur als Platzhalter wie [Betrag 1]. Für Geld nimm genau den Platzhalter aus Peters letzter Nachricht. Erfinde nie eine Zahl.",
        "Geld, Wochenziel und Festhalten nur, wenn Peter in seiner letzten Nachricht ausdrücklich darum bittet oder zustimmt.",
        "Behaupte nie, du hättest etwas gespeichert, gemerkt oder geändert. Life bestätigt selbst, was geklappt hat.");

    /// <summary>Checks up to three proposals. Each sees the state after the one before, so three cannot pass a limit together.</summary>
    public static IReadOnlyList<CoachAction> CheckActions(JsonNode? actions, ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var result = new List<CoachAction>();
        if (actions is not JsonArray list)
        {
            return result;
        }

        var notes = context.Notes;
        var projects = context.Projects.ToDictionary(p => p.Name, p => p.Status, StringComparer.OrdinalIgnoreCase);
        foreach (var node in list.Take(MaxActions))
        {
            if (node is not JsonObject proposal || Check(proposal, context with { Notes = notes, Projects = [.. projects.Select(p => (p.Key, p.Value))] }) is not { } action)
            {
                continue;
            }

            switch (action)
            {
                case Remember:
                    notes++;
                    break;
                case ParkProject park:
                    projects[park.Name] = "parked";
                    break;
                case ActivateProject activate:
                    projects[activate.Name] = "active";
                    break;
            }

            result.Add(action);
        }

        return result;
    }

    private static string Text(JsonObject proposal, string key)
        => proposal[key] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String ? value.GetValue<string>() : "";

    private static CoachAction? Check(JsonObject proposal, ActionContext context)
    {
        switch (Text(proposal, "art"))
        {
            case "merken":
                var note = Clean(Text(proposal, "text"), MaxNoteLength);
                return note.Length < 3 ? null
                    : context.Notes >= MaxNotes ? new Refused($"Der Coach weiß schon {MaxNotes} Dinge. Streich unten etwas.")
                    : new Remember(note);
            case "vergessen":
                return proposal["nr"] is JsonValue nr && nr.GetValueKind() == System.Text.Json.JsonValueKind.Number && int.TryParse(nr.ToJsonString(), CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= context.Notes
                    ? new Forget(number)
                    : new Refused("Diesen Punkt kennt der Coach nicht.");
            case "festhalten":
                var capture = Clean(Text(proposal, "text"), 1000);
                return capture.Length >= 3 ? new Capture(capture) : null;
            case "wochenziel":
                var goal = Clean(Text(proposal, "text"), 200);
                return goal.Length >= 3 ? new WeekGoal(goal) : null;
            case "projekt_parken":
            case "projekt_aktivieren":
                return CheckProject(Text(proposal, "art") == "projekt_parken", Clean(Text(proposal, "name"), 60), context);
            case "saison_vorschlag":
                return CheckSeason(proposal, context);
            case "sparziel_ziel":
            case "ruecklage":
            case "sparrate":
                return CheckMoney(Text(proposal, "art"), proposal, context);
            default:
                return null;
        }
    }

    private static CoachAction? CheckSeason(JsonObject proposal, ActionContext context)
    {
        if (context.SeasonRunning)
        {
            return new Refused("Die Saison läuft schon. Ziele legst du unter Leben → Saison an.");
        }

        var ideas = new List<(string Area, string Title)>();
        foreach (var node in (proposal["ziele"] as JsonArray ?? []).Take(12))
        {
            if (node is not JsonObject goal)
            {
                continue;
            }

            var area = Text(goal, "bereich");
            var title = Clean(Text(goal, "text"), 80);
            if (title.Length >= 3 && Life.Web.Projects.ProjectRules.Areas.Any(a => a.Code == area) && ideas.All(i => i.Area != area))
            {
                ideas.Add((area, title));
            }
        }

        return ideas.Count > 0 ? new SeasonIdeas(ideas) : null;
    }

    private static CoachAction CheckProject(bool park, string wanted, ActionContext context)
    {
        var project = context.Projects.FirstOrDefault(p => string.Equals(p.Name, wanted, StringComparison.OrdinalIgnoreCase));
        var active = context.Projects.Where(p => p.Status == "active").Select(p => p.Name).ToList();
        if (park)
        {
            return project.Name is not null && project.Status == "active"
                ? new ParkProject(project.Name)
                : new Refused(active.Count > 0 ? $"Ein aktives Projekt mit diesem Namen gibt es nicht. Aktiv: {string.Join(", ", active)}." : "Gerade ist kein Projekt aktiv.");
        }

        return project.Name is null ? new Refused("Ein Projekt mit diesem Namen gibt es nicht. Leg es unter Plan → Projekte an.")
            : project.Status == "active" ? new Refused($"„{project.Name}“ ist schon aktiv.")
            : active.Count >= Life.Web.Projects.ProjectRules.Limit ? new Refused("Drei Projekte sind aktiv. Park zuerst eines unter Plan → Projekte.")
            : new ActivateProject(project.Name);
    }

    private static CoachAction CheckMoney(string kind, JsonObject proposal, ActionContext context)
    {
        // Only a placeholder from the person's own message counts. A number from Claude would be invented.
        var placeholder = Text(proposal, "betrag").Trim();
        if (!AmountPlaceholder().IsMatch(placeholder) || !context.Amounts.TryGetValue(placeholder, out var typed))
        {
            return new Refused("Nenn mir den Betrag mit Euro-Zeichen, etwa „450 €“.");
        }

        if (MoneyRules.Cents(typed, MaxCents) is not { } cents)
        {
            return new Refused("Den Betrag konnte ich nicht lesen.");
        }

        if (kind != "sparziel_ziel")
        {
            return kind == "ruecklage" ? new Reserve(cents) : new SavingsRate(cents);
        }

        var wanted = Text(proposal, "ziel").Trim();
        var pot = context.SavingsPots.FirstOrDefault(p => string.Equals(p, wanted, StringComparison.OrdinalIgnoreCase));
        return pot is null ? new Refused(context.SavingsPots.Count > 0 ? $"Ein Sparziel mit diesem Namen gibt es nicht. Vorhanden: {string.Join(", ", context.SavingsPots)}." : "Es gibt noch kein Sparziel. Leg es unter Geld → Sparziele an.")
            : cents == 0 ? new Refused("Eine Zielsumme von 0 € geht nicht.")
            : new SavingsTarget(pot, cents);
    }

    /// <summary>The line Life puts under the coach's answer. Life writes it, not Claude, so the coach never claims what did not happen.</summary>
    public static string Confirmation(CoachAction action) => action switch
    {
        Remember r => $"✓ Gemerkt: {r.Text}",
        Forget f => $"✓ Vergessen: Punkt {f.Number}.",
        Capture c => $"✓ Auf Heute: {(c.Text.Length > 80 ? c.Text[..79] + "…" : c.Text)}",
        WeekGoal w => $"✓ Wochenziel gesetzt: {w.Text}",
        ParkProject p => $"✓ Geparkt: „{p.Name}“.",
        ActivateProject a => $"✓ Aktiv: „{a.Name}“.",
        SavingsTarget s => $"✓ Gespeichert: Ziel für „{s.Pot}“ ist jetzt {MoneyRules.Euro(s.Cents)}.",
        Reserve r => $"✓ Gespeichert: Rücklage steht jetzt bei {MoneyRules.Euro(r.Cents)}.",
        SavingsRate s => $"✓ Gespeichert: Sparrate ist jetzt {MoneyRules.Euro(s.Cents)} pro Monat.",
        SeasonIdeas s => $"✓ {(s.Ideas.Count == 1 ? "Ein Ziel liegt" : $"{s.Ideas.Count} Ziele liegen")} auf der Saison-Seite bereit: Leben → Saison.",
        Refused r => $"Nicht geändert: {r.Message}",
        _ => "",
    };

    /// <summary>Patterns Life recognises; the coach names at most one, in Peter's language of "Brillen".</summary>
    public static IReadOnlyList<string> Patterns(PatternInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var lines = new List<string>();
        if (input.NewIdeas > 0 && input.Stalled.Count > 0)
        {
            lines.Add($"Neue-Idee-Brille: {(input.NewIdeas == 1 ? "eine neue Idee" : $"{input.NewIdeas} neue Ideen")}, während {string.Join(" und ", input.Stalled.Take(2))} stockt. Schlag vor, die Idee zu parken und beim stockenden Projekt einen Schritt von fünf Minuten zu machen.");
        }

        if (input.Pushed.Count > 0)
        {
            lines.Add($"Aufschieben: „{input.Pushed[0]}“ ist dreimal oder öfter verschoben. Schlag einen Start von fünf Minuten vor oder einen Termin mit jemandem.");
        }

        var underestimated = input.Estimates.Count(e => e.Estimated > 0 && e.Actual >= 2 * e.Estimated);
        if (underestimated >= 2)
        {
            lines.Add($"Zeitblindheit: {underestimated} Aufgaben haben mindestens doppelt so lange gedauert wie geschätzt. Schlag vor, Schätzungen zu verdoppeln.");
        }

        if (input.RunningMinutes >= LongFocusMinutes)
        {
            lines.Add($"Hyperfokus: Die Stoppuhr läuft seit {Life.Web.Projects.ProjectRules.Duration(input.RunningMinutes.Value)} am Stück. Erinner an eine Pause und an den Plan für heute.");
        }

        return [.. lines.Take(3)];
    }

    /// <summary>Days without movement of an active project.</summary>
    public static int StallDaysOf(DateTime movedAt, DateOnly today) => Math.Max(0, today.DayNumber - DateOnly.FromDateTime(movedAt).DayNumber);

    /// <summary>A stalled project: ten days without movement, or 80 percent and more (the last part is the hardest).</summary>
    public static bool Stalls(string status, int stallDays, int? percent) => status == "active" && (stallDays >= StallDays || percent >= EightyPercent);

    /// <summary>"heute", "gestern", "vor 3 Tagen": no date ever goes to Claude.</summary>
    public static string RelativeDay(DateOnly day, DateOnly today) => (today.DayNumber - day.DayNumber) switch
    {
        <= 0 => "heute",
        1 => "gestern",
        var n => $"vor {n} Tagen",
    };

    /// <summary>Items that act on the bottleneck and lie on now or week longer than three days. Life names at most two.</summary>
    public static IReadOnlyList<string> BottleneckWarnings(IEnumerable<(string Text, int Days)> lingering)
        => [.. lingering.Where(l => l.Days > BottleneckDays).Take(2).Select(l => $"„{(l.Text.Length > 70 ? l.Text[..70] : l.Text)}“ wirkt auf den Engpass und liegt seit {l.Days} Tagen.")];

    /// <summary>The body for Claude: counts of training and words, never a sleep time, a pulse, a weight or a score.</summary>
    public static string BodyLine(int strength, int strengthGoal, int zone2Minutes, int intervals, string? recoveryWord, bool shortNights, bool trainingDayOpen)
    {
        var parts = new List<string> { $"Training diese Woche: Kraft {strength} von {strengthGoal}, Zone 2 {zone2Minutes} von 180 Minuten, Intervalle {intervals} von 1" };
        if (recoveryWord is not null)
        {
            parts.Add($"Erholung laut Morgenfrage: {recoveryWord}");
        }

        if (shortNights)
        {
            parts.Add("Schlaf: mehrere kurze Nächte in Folge");
        }

        if (trainingDayOpen)
        {
            parts.Add("Heute ist ein Trainingstag, die Einheit ist noch offen");
        }

        return "Körper (verdichtet):\n" + string.Join('\n', parts);
    }
}
