using System.Globalization;

namespace Life.Web.Body;

public sealed record Exercise(string Code, string Name, string Muscle, int MinReps, int MaxReps, string Hint, string? Harder = null, bool Seconds = false);

/// <summary>The person's training plan. Maps are keyed by muscle; a copy is changed, never the original.</summary>
public sealed record TrainingPlan(
    DateOnly BlockStart,
    int SessionsPerWeek,
    IReadOnlyDictionary<string, int> Volume,
    IReadOnlyDictionary<string, string[]> Choice,
    IReadOnlyDictionary<string, int> Reps,
    int SessionNumber);

public sealed record PlannedExercise(string Code, string Name, string Muscle, int Sets, int TargetReps, bool Seconds, string Hint, int RestSeconds);

public sealed record Session(int Week, string Effort, IReadOnlyList<PlannedExercise> Exercises);

public sealed record Result(string Exercise, IReadOnlyList<int> Reps);

public sealed record MuscleFeedback(string? Pump, string? Soreness, string? Joints);

/// <summary>
/// Strength training after the model of RP Hypertrophy, built for home: kettlebell, TRX, bands, body weight.
/// Blocks of five weeks: four weeks of build-up with less and less distance to failure, one week of deload.
/// After each session pump, soreness and joints adjust the sets per muscle group. Pure, without a database.
/// </summary>
public static class TrainingRules
{
    public const int MaxVolume = 5;
    public const int BlockWeeks = 5;

    public static readonly IReadOnlyList<(string Code, string Name)> Muscles =
    [
        ("legs", "Beine"), ("hips", "Hüfte und Beinrückseite"), ("push", "Brust und Drücken"), ("pull", "Rücken"),
        ("shoulders", "Schultern"), ("arms", "Arme"), ("core", "Rumpf"),
    ];

    public static readonly IReadOnlyList<Exercise> Exercises =
    [
        new("goblet", "Goblet-Kniebeuge", "legs", 8, 20, "Kettlebell vor der Brust, Knie zeigen über die Zehen, tief und kontrolliert, Fersen bleiben am Boden.", "goblet-pause"),
        new("goblet-pause", "Goblet-Kniebeuge mit 3 Sekunden Pause unten", "legs", 6, 15, "Unten drei Sekunden halten, dann kräftig hoch."),
        new("split", "Bulgarische Kniebeuge", "legs", 8, 15, "Hinterer Fuß auf Sofa oder Stuhl, vorderes Knie stabil, Oberkörper leicht nach vorn. Pro Seite zählen.", "split-kb"),
        new("split-kb", "Bulgarische Kniebeuge mit Kettlebell", "legs", 6, 12, "Kettlebell in der Hand auf der Seite des hinteren Beins. Pro Seite zählen."),
        new("lunge", "Ausfallschritt rückwärts", "legs", 8, 16, "Großer Schritt nach hinten, hinteres Knie fast zum Boden, vorne über die Ferse hochdrücken. Pro Seite zählen."),
        new("swing", "Kettlebell-Swing", "hips", 12, 25, "Bewegung kommt aus der Hüfte, Rücken gerade, Arme sind nur Seile. Oben Po und Bauch fest."),
        new("rdl", "Einbeiniges Kreuzheben mit Kettlebell", "hips", 8, 15, "Hüfte nach hinten schieben, Rücken lang, Standknie leicht gebeugt. Pro Seite zählen.", "rdl-pause"),
        new("rdl-pause", "Einbeiniges Kreuzheben, 3 Sekunden ablassen", "hips", 6, 12, "Langsam ablassen, unten kurz halten. Pro Seite zählen."),
        new("trx-curl", "TRX-Beinbeuger", "hips", 8, 15, "Fersen in den Schlaufen, Hüfte oben halten, Fersen zum Po ziehen."),
        new("pushup", "Liegestütz", "push", 6, 20, "Körper wie ein Brett, Ellbogen etwa 45 Grad vom Körper, Brust fast zum Boden. Zu schwer: Hände erhöht.", "pushup-feet"),
        new("pushup-feet", "Liegestütz, Füße erhöht", "push", 6, 15, "Füße auf Stuhl oder Sofa, sonst wie normale Liegestütze."),
        new("trx-press", "TRX-Brustdrücken", "push", 8, 15, "Je steiler du stehst, desto leichter. Zum Steigern Füße weiter nach hinten."),
        new("kb-floor", "Kettlebell-Bodendrücken", "push", 8, 15, "Auf dem Rücken liegen, Oberarm landet sanft am Boden, dann gerade hoch drücken. Pro Seite zählen."),
        new("trx-row", "TRX-Rudern", "pull", 8, 20, "Körper gerade, Schulterblätter zusammen, Ellbogen nah am Körper. Flacher heißt schwerer.", "trx-row-pause"),
        new("trx-row-pause", "TRX-Rudern mit 2 Sekunden oben", "pull", 6, 15, "Oben zwei Sekunden halten, langsam zurück."),
        new("kb-row", "Einarmiges Kettlebell-Rudern", "pull", 8, 15, "Eine Hand auf Stuhl oder Knie, Rücken flach, Ellbogen zur Hüfte ziehen. Pro Seite zählen."),
        new("band-lat", "Latzug mit Band", "pull", 10, 20, "Band oben an Tür oder Haken, kniend die Ellbogen nach unten zu den Rippen ziehen."),
        new("kb-press", "Kettlebell-Schulterdrücken, halbkniend", "shoulders", 6, 15, "Ein Knie am Boden, Bauch fest, Kettlebell gerade nach oben. Pro Seite zählen."),
        new("band-raise", "Seitheben mit Band", "shoulders", 12, 25, "Auf dem Band stehen, Arme leicht gebeugt bis Schulterhöhe heben."),
        new("face-pull", "Face Pull mit Band oder TRX", "shoulders", 12, 25, "Zur Stirn ziehen, Ellbogen hoch und weit, gut für die Haltung."),
        new("band-curl", "Bizeps-Curl mit Band", "arms", 10, 25, "Ellbogen bleiben am Körper, langsam ablassen."),
        new("trx-triceps", "TRX-Trizepsdrücken", "arms", 8, 20, "Nur die Ellbogen beugen, Hände Richtung Stirn, dann strecken."),
        new("band-triceps", "Trizepsdrücken mit Band", "arms", 12, 25, "Band oben befestigt, Ellbogen am Körper, nur die Unterarme nach unten strecken."),
        new("plank", "Unterarmstütz", "core", 20, 60, "Po fest, Rippen runter, Körper gerade. Zählt in Sekunden.", "body-saw", true),
        new("body-saw", "TRX Body Saw", "core", 6, 15, "Füße in den Schlaufen, im Unterarmstütz vor und zurück schieben."),
        new("dead-bug", "Dead Bug", "core", 8, 16, "Rücken bleibt am Boden, Arm und Gegenbein langsam strecken. Pro Seite zählen."),
        new("suitcase", "Kettlebell-Koffertragen", "core", 20, 60, "Kettlebell in einer Hand, aufrecht gehen ohne zu kippen. Sekunden pro Seite.", Seconds: true),
    ];

    public static readonly IReadOnlyDictionary<string, int> StartVolume = new Dictionary<string, int>
    {
        ["legs"] = 2, ["hips"] = 2, ["push"] = 2, ["pull"] = 2, ["shoulders"] = 1, ["arms"] = 1, ["core"] = 2,
    };

    /// <summary>Reps in reserve per week of the block. Week five is the deload.</summary>
    public static readonly IReadOnlyList<int> RepsInReserve = [3, 2, 1, 1, 4];

    /// <summary>Training days per sessions a week, 0 is Monday.</summary>
    public static readonly IReadOnlyDictionary<int, int[]> TrainingDays = new Dictionary<int, int[]> { [2] = [1, 4], [3] = [0, 2, 4], [4] = [0, 1, 3, 4] };

    public static readonly IReadOnlyList<(string Code, string Name)> Pump = [("low", "wenig"), ("medium", "mittel"), ("high", "stark")];
    public static readonly IReadOnlyList<(string Code, string Name)> Soreness = [("none", "kein Muskelkater"), ("gone", "war da, ist weg"), ("still", "noch da")];
    public static readonly IReadOnlyList<(string Code, string Name)> Joints = [("fine", "gut"), ("pulls", "zieht"), ("hurts", "schmerzt")];

    public static Exercise? Find(string? code) => Exercises.FirstOrDefault(e => e.Code == code);

    public static string MuscleName(string code) => Muscles.FirstOrDefault(m => m.Code == code).Name ?? code;

    public static TrainingPlan Start(DateOnly monday) => new(monday, 3, new Dictionary<string, int>(StartVolume),
        new Dictionary<string, string[]>
        {
            ["legs"] = ["goblet", "split"], ["hips"] = ["swing", "rdl"], ["push"] = ["pushup", "trx-press"], ["pull"] = ["trx-row", "kb-row"],
            ["shoulders"] = ["kb-press", "face-pull"], ["arms"] = ["band-curl", "trx-triceps"], ["core"] = ["plank", "dead-bug"],
        },
        new Dictionary<string, int>(), 0);

    /// <summary>Week in the block, 1 to 5. Week five is the deload.</summary>
    public static int BlockWeek(DateOnly blockStart, DateOnly day) => ((((int)Math.Floor((day.DayNumber - blockStart.DayNumber) / 7.0) % BlockWeeks) + BlockWeeks) % BlockWeeks) + 1;

    public static string Effort(int week) => week switch
    {
        5 => "Entlastung, locker bleiben",
        4 => "0 bis 1 Wiederholung vor Schluss",
        _ => string.Create(CultureInfo.InvariantCulture, $"{RepsInReserve[week - 1]} Wiederholungen vor Schluss"),
    };

    /// <summary>After week five a new block starts on the Monday: a little less volume than at the end, never below the start.</summary>
    public static TrainingPlan Refresh(TrainingPlan plan, DateOnly monday)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return monday.DayNumber - plan.BlockStart.DayNumber < BlockWeeks * 7 ? plan
            : plan with { BlockStart = monday, Volume = Muscles.ToDictionary(m => m.Code, m => Math.Max(StartVolume[m.Code], plan.Volume.GetValueOrDefault(m.Code, StartVolume[m.Code]) - 1)) };
    }

    public static Session Plan(TrainingPlan plan, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var week = BlockWeek(plan.BlockStart, day);
        return new Session(week, Effort(week), [.. Muscles.Select(m =>
        {
            var exercise = Find(plan.Choice.GetValueOrDefault(m.Code)?[plan.SessionNumber % 2]) ?? Exercises.First(e => e.Muscle == m.Code);
            var volume = plan.Volume.GetValueOrDefault(m.Code, StartVolume[m.Code]);
            var sets = week == 5 ? Math.Max(1, (int)Math.Round(volume / 2.0, MidpointRounding.AwayFromZero)) : volume;
            var step = exercise.Seconds ? 5 : 1;
            var target = plan.Reps.TryGetValue(exercise.Code, out var last)
                ? week == 5 ? last : Math.Min(exercise.MaxReps, last + step)
                : exercise.MinReps + (int)Math.Round((exercise.MaxReps - exercise.MinReps) / 3.0, MidpointRounding.AwayFromZero);
            return new PlannedExercise(exercise.Code, exercise.Name, m.Code, sets, target, exercise.Seconds, exercise.Hint, m.Code is "arms" or "core" or "shoulders" ? 60 : 90);
        })]);
    }

    /// <summary>After a session: remember the reps, adjust the sets per muscle, swap an exercise that hurts. Returns the new plan and German hints.</summary>
    public static (TrainingPlan Plan, IReadOnlyList<string> Hints) After(TrainingPlan plan, DateOnly day, IReadOnlyList<Result> results, IReadOnlyDictionary<string, MuscleFeedback> feedback)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(feedback);
        var volume = new Dictionary<string, int>(plan.Volume);
        var choice = plan.Choice.ToDictionary(c => c.Key, c => c.Value.ToArray());
        var reps = new Dictionary<string, int>(plan.Reps);
        var hints = new List<string>();
        var week = BlockWeek(plan.BlockStart, day);

        foreach (var result in results)
        {
            var done = result.Reps.Where(r => r > 0).ToList();
            if (Find(result.Exercise) is not { } exercise || done.Count == 0)
            {
                continue;
            }

            var mean = (int)Math.Round(done.Average(), MidpointRounding.AwayFromZero);
            reps[exercise.Code] = mean;
            if (mean >= exercise.MaxReps && exercise.Harder is { } harder && choice.TryGetValue(exercise.Muscle, out var slots) && Array.IndexOf(slots, exercise.Code) is var slot and >= 0)
            {
                slots[slot] = harder;
                hints.Add($"{exercise.Name}: obere Grenze erreicht. Nächstes Mal {Find(harder)!.Name}.");
            }
        }

        foreach (var (muscle, name) in Muscles)
        {
            if (!feedback.TryGetValue(muscle, out var said))
            {
                continue;
            }

            var current = volume.GetValueOrDefault(muscle, StartVolume[muscle]);
            if (said.Joints == "hurts")
            {
                volume[muscle] = Math.Max(1, current - 1);
                var slots = choice[muscle];
                var now = slots[plan.SessionNumber % 2];
                var other = Exercises.FirstOrDefault(e => e.Muscle == muscle && !slots.Contains(e.Code) && !Exercises.Any(x => x.Harder == e.Code));
                if (other is not null)
                {
                    slots[Array.IndexOf(slots, now)] = other.Code;
                    hints.Add($"{name}: Gelenke schmerzen. Ein Satz weniger, ab jetzt {other.Name}. Hält der Schmerz an, lass es ärztlich abklären.");
                }

                continue;
            }

            // In weeks four and five the sets stay.
            if (week >= 4)
            {
                continue;
            }

            var recovered = said.Soreness is "none" or "gone";
            if (said.Soreness == "still" && said.Pump == "high")
            {
                volume[muscle] = Math.Max(1, current - 1);
            }
            else if (recovered && said.Pump is "low" or "medium" && current < MaxVolume)
            {
                volume[muscle] = current + 1;
            }
        }

        return (plan with { Volume = volume, Choice = choice, Reps = reps, SessionNumber = plan.SessionNumber + 1 }, hints);
    }

    /// <summary>Swaps the exercise of a muscle in the running slot for the next one not chosen yet.</summary>
    public static TrainingPlan Swap(TrainingPlan plan, string? muscle)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (muscle is null || !plan.Choice.TryGetValue(muscle, out var current))
        {
            return plan;
        }

        var slots = current.ToArray();
        var slot = plan.SessionNumber % 2;
        var rest = Exercises.Where(e => e.Muscle == muscle && !slots.Contains(e.Code)).Select(e => e.Code).ToList();
        if (rest.Count == 0)
        {
            return plan;
        }

        slots[slot] = rest[0];
        var choice = plan.Choice.ToDictionary(c => c.Key, c => c.Value);
        choice[muscle] = slots;
        return plan with { Choice = choice };
    }

    /// <summary>Planned strength days missed in a row, counting back from yesterday. Before the first session nothing is missed.</summary>
    public static int MissedInARow(int sessionsPerWeek, IReadOnlyCollection<DateOnly> strengthDays, DateOnly today, DateOnly? first, int lookBack = 14)
    {
        ArgumentNullException.ThrowIfNull(strengthDays);
        if (first is not { } since)
        {
            return 0;
        }

        var days = TrainingDays.GetValueOrDefault(sessionsPerWeek, TrainingDays[3]);
        var missed = 0;
        for (var i = 1; i <= lookBack; i++)
        {
            var day = today.AddDays(-i);
            if (day <= since)
            {
                break;
            }

            if (!days.Contains(((int)day.DayOfWeek + 6) % 7))
            {
                continue;
            }

            if (strengthDays.Contains(day))
            {
                break;
            }

            missed++;
        }

        return missed;
    }

    public static bool IsTrainingDay(int sessionsPerWeek, DateOnly day) => TrainingDays.GetValueOrDefault(sessionsPerWeek, TrainingDays[3]).Contains(((int)day.DayOfWeek + 6) % 7);
}
