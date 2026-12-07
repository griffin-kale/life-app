using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Life.Web.Money;

public sealed record PotState(long Frame, long Rest, string Display, bool Over);

public sealed record MoneyProfile(long Income, long Fixed, long Weekly, IReadOnlyList<(string Name, long Cents)> Debts, long Reserve, long SavingsRate, int BufferMonths);

public sealed record MoneyStep(int Number, string Title, string Explanation, bool Done, double? Progress = null);

/// <summary>
/// Money for the family: pure rules, amounts always in cents. Life gives no financial or investment advice.
/// </summary>
public static partial class MoneyRules
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public const int MaxCents = 10_000_000;

    public static readonly IReadOnlyList<int> BufferChoices = [3, 6, 9, 12];

    public static readonly IReadOnlyList<(string Code, string Name)> ItemKinds = [("income", "Einnahmen"), ("fixed", "Feste Kosten"), ("debt", "Konsumschulden")];

    [GeneratedRegex(@"(\d{1,5})(?:[.,](\d{1,2}))?\s*(€|eur(?:o)?\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex AmountPattern();

    [GeneratedRegex(@"\b(für|bei|im|beim|euro)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FillerWords();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static string Euro(long cents)
    {
        var value = cents / 100m;
        return (cents % 100 == 0 ? value.ToString("#,0", German) : value.ToString("#,0.00", German)) + " €";
    }

    /// <summary>Reads "12,50 Bäcker", "Bäcker 12.50 €", "Tanken 60" or "3,99€ Milch". An amount with a comma or a euro sign beats a bare count like "2 Brötchen".</summary>
    public static (int Cents, string What)? ParseAmount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var matches = AmountPattern().Matches(text).ToList();
        if (matches.Count == 0)
        {
            return null;
        }

        var match = matches.FirstOrDefault(m => m.Groups[2].Success || m.Groups[3].Success) ?? matches[^1];
        var cents = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 100
            + (match.Groups[2].Success ? int.Parse(match.Groups[2].Value.PadRight(2, '0'), CultureInfo.InvariantCulture) : 0);
        if (cents is <= 0 or > MaxCents)
        {
            return null;
        }

        var what = Spaces().Replace(FillerWords().Replace(text[..match.Index] + " " + text[(match.Index + match.Length)..], " "), " ").Trim();
        return (cents, what.Length == 0 ? "Ausgabe" : what[..Math.Min(what.Length, 120)]);
    }

    /// <summary>
    /// The week of a pot. From Friday on Life shows the rest as a range: who sees the exact rest towards the end spends more, says a study.
    /// What was left over goes into the next week, at most one week's amount.
    /// </summary>
    public static PotState State(long budget, long spent, long carry, int weekday)
    {
        var frame = budget + Math.Max(0, Math.Min(carry, budget));
        var rest = frame - spent;
        if (rest < 0)
        {
            return new PotState(frame, rest, $"{Euro(-rest)} drüber", true);
        }

        if (weekday >= 4)
        {
            static long Ten(double x) => (long)Math.Round(x / 1000, MidpointRounding.AwayFromZero) * 1000;
            var from = Ten(rest * 0.75);
            var to = Math.Max(from + 1000, Ten(rest * 1.25));
            return new PotState(frame, rest, rest < 1500 ? "fast leer" : $"noch etwa {Euro(from).Replace(" €", "", StringComparison.Ordinal)}–{Euro(to)}", false);
        }

        return new PotState(frame, rest, $"noch {Euro(rest)}", false);
    }

    /// <summary>Monday is 0.</summary>
    public static int Weekday(DateOnly day) => ((int)day.DayOfWeek + 6) % 7;

    public static DateOnly Monday(DateOnly day) => day.AddDays(-Weekday(day));

    /// <summary>Monthly spending: fixed costs plus the weekly pots over 52 weeks a year.</summary>
    public static long Monthly(MoneyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Fixed + (long)Math.Round(profile.Weekly * 52 / 12.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Steps after Dave Ramsey's Baby Steps, adapted to German advice (Verbraucherzentrale: an emergency fund of three to six months of spending,
    /// more for the self-employed) and Peter's aim of a year's buffer.
    /// </summary>
    public static IReadOnlyList<MoneyStep> Steps(MoneyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var month = Monthly(profile);
        var debts = profile.Debts.Sum(d => d.Cents);
        var smallest = profile.Debts.OrderBy(d => d.Cents).FirstOrDefault();
        var share = profile.Income > 0 ? (double)profile.SavingsRate / profile.Income : 0;
        double Part(double x) => Math.Min(1, x);
        return
        [
            new(1, "Überblick", "Einnahmen, feste Kosten und Wochentöpfe stehen in Life.", profile.Income > 0 && (profile.Fixed > 0 || profile.Weekly > 0)),
            new(2, "Mehr rein als raus", $"Einnahmen über den Ausgaben. Gerade: {Euro(profile.Income)} rein, {Euro(month)} raus im Monat.", profile.Income > 0 && profile.Income > month, month > 0 ? Part((double)profile.Income / month) : 0),
            new(3, "Erster Notgroschen", $"Eine Monatsausgabe auf dem Tagesgeld, also {Euro(month)}.", month > 0 && profile.Reserve >= month, month > 0 ? Part((double)profile.Reserve / month) : 0),
            new(4, "Konsumschulden weg", debts > 0 ? $"Noch {Euro(debts)}. Kleinste zuerst tilgen, dann die nächste: {smallest.Name}." : "Keine Konsumschulden eingetragen. Die Baufinanzierung zählt hier nicht.", debts == 0),
            new(5, "Puffer voll", $"{profile.BufferMonths} Monatsausgaben Rücklage, also {Euro(month * profile.BufferMonths)}. Die Verbraucherzentrale rät zu drei bis sechs, Selbstständigen zu mehr.", month > 0 && profile.Reserve >= month * profile.BufferMonths, month > 0 ? Part((double)profile.Reserve / (month * profile.BufferMonths)) : 0),
            new(6, "15 Prozent sparen", $"Jeden Monat automatisch mindestens 15 Prozent der Einnahmen zurücklegen oder anlegen. Gerade {Math.Round(share * 100)} Prozent.", share >= 0.15, Part(share / 0.15)),
            new(7, "Vermögen und passives Einkommen", "Langfristig breit gestreut anlegen. Wie genau, klärst du mit einer unabhängigen Beratung.", false),
        ];
    }

    public static MoneyStep Current(IReadOnlyList<MoneyStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return steps.FirstOrDefault(s => !s.Done) ?? steps[^1];
    }

    /// <summary>Pocket money: the weekly amount for every Monday since the start (the start day counts when it is a Monday), minus spendings.</summary>
    public static long Allowance(long weekly, DateOnly start, DateOnly today, long spent)
    {
        var days = today.DayNumber - start.DayNumber;
        var startWeekday = Weekday(start);
        var mondays = days < 0 ? 0 : (days + startWeekday) / 7 + (startWeekday == 0 ? 1 : 0);
        return mondays * weekly - spent;
    }

    /// <summary>Parses an amount typed into a field: "150", "12,50", "1.200". Null when it is no amount.</summary>
    public static long? Cents(string? text, long max = MaxCents)
    {
        var clean = (text ?? "").Replace("€", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Trim();
        if (clean.Contains(',', StringComparison.Ordinal))
        {
            clean = clean.Replace(".", "", StringComparison.Ordinal).Replace(',', '.');
        }
        else if (Regex.IsMatch(clean, @"^\d{1,3}(\.\d{3})+$"))
        {
            clean = clean.Replace(".", "", StringComparison.Ordinal);
        }

        return decimal.TryParse(clean, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var euros) && euros > 0 && Math.Round(euros * 100) <= max && decimal.Round(euros, 2) == euros
            ? (long)(euros * 100)
            : null;
    }

    /// <summary>Which pot fits a spending. Only the words of the spending and the pot names go to Claude, never the amount.</summary>
    public static string PotPrompt(string what, IReadOnlyList<string> pots)
    {
        ArgumentNullException.ThrowIfNull(pots);
        return string.Join("\n\n",
            "GELD",
            "Ordne eine Haushaltsausgabe einem Topf zu.",
            "Töpfe: " + string.Join(", ", pots),
            "Ausgabe: " + what[..Math.Min(what.Length, 200)],
            "Antworte nur mit JSON: {\"pot\": string (genau einer der Töpfe)}");
    }

    /// <summary>Claude's answer counts only when it names one of the pots exactly (case aside).</summary>
    public static string? CheckPot(JsonObject? answer, IReadOnlyList<string> pots)
    {
        ArgumentNullException.ThrowIfNull(pots);
        return answer?["pot"] is JsonValue value && value.TryGetValue<string>(out var name)
            ? pots.FirstOrDefault(p => string.Equals(p, name.Trim(), StringComparison.OrdinalIgnoreCase))
            : null;
    }
}
