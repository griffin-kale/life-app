namespace Life.Web.Core;

/// <summary>What the start screen shows right now. Only one of them at a time.</summary>
public enum DayPart
{
    Today,
    Sport,
    Evening,
    Closed,
}

/// <summary>
/// The core for 2027 (Peter, 26.12.2026): three things in the morning, sport at noon, a routine in the evening, one hour on Sunday.
/// Pure rules about the clock, without a database.
/// </summary>
public static class CoreRules
{
    /// <summary>So many things stand open on Today at once. A new one needs a free place.</summary>
    public const int MaxThings = 3;

    public const int SportMinutes = 20;
    public const int ReflectionMinutes = 3;

    /// <summary>The three kinds of sport and of rest the sport page offers, codes of the workouts and rest sessions.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> SportKinds = [("strength", "Kraft"), ("zone2", "Laufen"), ("mobility", "Dehnen")];
    public static readonly IReadOnlyList<(string Code, string Name)> PauseKinds = [("silence", "Stille"), ("breath", "Atmen"), ("nsdr", "NSDR")];

    /// <summary>Anything unknown counts as strength.</summary>
    public static string SportKind(string? code) => SportKinds.Any(k => k.Code == code) ? code! : SportKinds[0].Code;
    public const int RestMinutes = 10;
    public const int SundayMinutes = 60;
    public const int SundaySteps = 5;
    public const int MaxReflection = 1500;

    /// <summary>Sport stays on the start screen for two hours, then the things come back.</summary>
    public const int SportWindow = 120;

    /// <summary>The evening never begins before five, whatever the settings say.</summary>
    public const int EarliestEvening = 17 * 60;

    /// <summary>Until four in the morning the evening belongs to the day before.</summary>
    public const int NightEnds = 4 * 60;

    public static readonly DateOnly SportStarts = new(2027, 1, 4);

    /// <summary>The five types of wealth under the codes Life already uses for the areas of life.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Wealth =
        [("time", "Zeit"), ("people", "Beziehungen"), ("rest", "Kopf"), ("body", "Körper"), ("money", "Geld")];

    public static bool IsSportDay(DateOnly day) => day >= SportStarts && day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>The day an evening routine counts for.</summary>
    public static DateOnly RoutineDay(DateOnly today, int minuteOfDay) => minuteOfDay < NightEnds ? today.AddDays(-1) : today;

    public static DayPart Now(DateOnly today, int minuteOfDay, int sportAt, int eveningAt, bool sportDone, bool closed)
    {
        if (minuteOfDay < NightEnds)
        {
            return closed ? DayPart.Closed : DayPart.Evening;
        }

        if (closed && minuteOfDay >= EarliestEvening)
        {
            return DayPart.Closed;
        }

        if (minuteOfDay >= Math.Max(eveningAt, EarliestEvening))
        {
            return DayPart.Evening;
        }

        return IsSportDay(today) && !sportDone && minuteOfDay >= sportAt && minuteOfDay < sportAt + SportWindow ? DayPart.Sport : DayPart.Today;
    }

    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>The week the hour plans: on Sunday the coming one, on any other day the running one.</summary>
    public static DateOnly PlannedWeek(DateOnly today) => today.DayOfWeek == DayOfWeek.Sunday ? today.AddDays(1) : Monday(today);

    /// <summary>Whole minutes left of the hour, never below zero.</summary>
    public static int MinutesLeft(DateTimeOffset startedAt, DateTimeOffset now) => Math.Clamp(SundayMinutes - (int)(now - startedAt).TotalMinutes, 0, SundayMinutes);
}
