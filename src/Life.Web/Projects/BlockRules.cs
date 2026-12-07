namespace Life.Web.Projects;

public enum BlockPhase
{
    Focus,
    Break,
    Over,
}

public sealed record MusicTestRow(string Music, int Blocks, int Flow, double? Share);

public sealed record MusicTestState(int Day, bool Over, IReadOnlyList<MusicTestRow> Rows, string? Best, string Sentence);

/// <summary>
/// Fixed focus blocks (0.27, Peter 31.10.2026): focus with a fixed break, music or silence, then a tap on how it went.
/// Pure rules for the tests. A block counts for a focus standard from 45 minutes of focus on.
/// </summary>
public static class BlockRules
{
    /// <summary>Focus and break in minutes. Fixed breaks went with less exhaustion in a study (Biwer et al. 2023).</summary>
    public static readonly IReadOnlyList<(int Focus, int Break)> Lengths = [(25, 5), (50, 10), (90, 20)];

    public static readonly IReadOnlyList<(string Code, string Name)> Music = [("classic", "Klassik"), ("wave", "Fokus-Welle"), ("noise", "Rauschen"), ("silence", "Stille")];

    public static readonly IReadOnlyList<(string Code, string Name)> Ratings = [("stuck", "zäh"), ("okay", "okay"), ("flow", "im Fluss")];

    /// <summary>The test alternates these three. Noise stays out, so that each kind has enough blocks after two weeks.</summary>
    public static readonly IReadOnlyList<string> TestMusic = ["classic", "wave", "silence"];

    public const int TestDays = 14;

    /// <summary>From this many rated blocks per kind on Life says something about that kind.</summary>
    public const int TestMinimum = 3;

    /// <summary>From this many minutes of focus a block counts as a phase for a focus standard (50 + 10, a little leeway).</summary>
    public const int PhaseMinutes = 45;

    /// <summary>A block that ended its break more than this long ago without being closed is closed by the next start.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromHours(1);

    public static bool LengthOk(int focus, int pause) => Lengths.Contains((focus, pause));

    public static string MusicName(string? code) => Music.FirstOrDefault(m => m.Code == code).Name ?? "Stille";

    public static string RatingName(string? code) => Ratings.FirstOrDefault(r => r.Code == code).Name ?? "";

    /// <summary>Where a block stands. Computed from the start and the lengths only, so the timer goes on while the app is closed.</summary>
    public static (BlockPhase Phase, int RemainingSeconds) Phase(DateTimeOffset start, int focus, int pause, DateTimeOffset now)
    {
        var passed = Math.Max(0, (now - start).TotalSeconds);
        if (passed < focus * 60)
        {
            return (BlockPhase.Focus, (int)Math.Ceiling(focus * 60 - passed));
        }

        return passed < (focus + pause) * 60 ? (BlockPhase.Break, (int)Math.Ceiling((focus + pause) * 60 - passed)) : (BlockPhase.Over, 0);
    }

    /// <summary>Minutes of focus a block brought: the time until the end, at most the planned focus.</summary>
    public static int FocusMinutes(DateTimeOffset start, int focus, DateTimeOffset end)
        => (int)Math.Clamp(Math.Floor((end - start).TotalMinutes), 0, focus);

    /// <summary>The next music in the test: the kind with the fewest blocks so far, in a fixed order on a tie.</summary>
    public static string NextTestMusic(IEnumerable<string> sofar)
    {
        var counts = sofar.GroupBy(m => m, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return TestMusic.OrderBy(m => counts.GetValueOrDefault(m)).ThenBy(m => TestMusic.ToList().IndexOf(m)).First();
    }

    public static int TestDay(DateOnly started, DateOnly today) => Math.Clamp(today.DayNumber - started.DayNumber + 1, 1, TestDays);

    public static bool TestRunning(DateOnly started, DateOnly today) => today.DayNumber - started.DayNumber < TestDays;

    /// <summary>
    /// The share of blocks "im Fluss" per kind. A kind wins only with enough blocks and at least ten points ahead;
    /// otherwise Life says plainly that there is no clear difference.
    /// </summary>
    public static MusicTestState Evaluate(IEnumerable<(string Music, string? Rating)> blocks, DateOnly started, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var list = blocks.ToList();
        var day = TestDay(started, today);
        var over = !TestRunning(started, today);
        var rows = TestMusic.Select(m =>
        {
            var rated = list.Where(b => b.Music == m && b.Rating is not null).ToList();
            var flow = rated.Count(b => b.Rating == "flow");
            return new MusicTestRow(m, rated.Count, flow, rated.Count >= TestMinimum ? (double)flow / rated.Count : null);
        }).ToList();
        var ranked = rows.Where(r => r.Share is not null).OrderByDescending(r => r.Share).ToList();
        var lead = over ? "Ergebnis" : "Bisher";
        if (ranked.Count < 2)
        {
            return new MusicTestState(day, over, rows, null, $"Noch zu wenige bewertete Blöcke. Ab {TestMinimum} pro Art zeigt Life einen Vergleich.");
        }

        if (ranked[0].Share - ranked[1].Share >= 0.1 - 1e-9)
        {
            var best = ranked[0].Music;
            return new MusicTestState(day, over, rows, best, $"{lead}: Mit {MusicName(best)} warst du am häufigsten im Fluss ({Math.Round(ranked[0].Share!.Value * 100)} %).");
        }

        return new MusicTestState(day, over, rows, null, $"{lead}: kein klarer Unterschied. Nimm, was dir gefällt.");
    }
}
