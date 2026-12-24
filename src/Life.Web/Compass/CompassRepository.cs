using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Claude;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;

namespace Life.Web.Compass;

public sealed record CompassState(string? BottleneckArea, string BottleneckText, DateOnly? OnboardedOn, IReadOnlyDictionary<string, int> Ratings);

/// <summary>Lifeline and compass of one person. Goals go to Claude only as pseudonyms and without a date, ratings never.</summary>
public sealed class CompassRepository(Database database, ClaudeClient claude, BerlinClock clock, Life.Web.Seasons.SeasonRepository seasons, Life.Web.Seasons.ChallengeRepository challenges)
{
    public async Task<IReadOnlyList<LifelineEntry>> LifelineAsync(Guid userId, CancellationToken cancellationToken = default)
        => LifelineRules.From(await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(string Level, string Goal, string Work)>(new CommandDefinition(
            "select level, goal, work from lifeline where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false));

    /// <summary>For Heute: the week's goal if it was saved since Monday, and the goal in twenty years. Null when empty.</summary>
    public async Task<(string? Week, string? Twenty)> TodayGoalsAsync(Guid userId, DateTimeOffset weekStart, CancellationToken cancellationToken = default)
    {
        var rows = (await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(string Level, string Goal)>(new CommandDefinition(
            "select level, goal from lifeline where user_id = @UserId and goal <> '' and (level = 'twenty' or (level = 'week' and changed_at >= @WeekStart))",
            new { UserId = userId, WeekStart = weekStart.ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)).ToList();
        return (rows.FirstOrDefault(r => r.Level == "week").Goal, rows.FirstOrDefault(r => r.Level == "twenty").Goal);
    }

    /// <summary>Saves one level. An empty goal is allowed: that is how a level is cleared.</summary>
    public async Task<bool> SaveLevelAsync(Guid userId, string? level, string? goal, string? work, CancellationToken cancellationToken = default)
    {
        if (LifelineRules.Find(level) is not { } known)
        {
            return false;
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into lifeline (user_id, level, goal, work) values (@UserId, @Level, @Goal, @Work)
            on conflict (user_id, level) do update set goal = excluded.goal, work = excluded.work, changed_at = now()
            """,
            new { UserId = userId, Level = known.Code, Goal = LifelineRules.CleanGoal(goal), Work = LifelineRules.CleanWork(work) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Suggests the goal for a level, derived only from the levels above it. Without a goal above there is no suggestion. Nothing is saved.</summary>
    public async Task<string?> SuggestAsync(Guid userId, string? level, CancellationToken cancellationToken = default)
    {
        var line = await LifelineAsync(userId, cancellationToken).ConfigureAwait(false);
        var index = line.ToList().FindIndex(e => e.Level.Code == level);
        var above = index <= 0 ? [] : line.Take(index).Where(e => e.Goal.Length > 0).Select(e => $"- {e.Level.Name}: {e.Goal}{(e.Work.Length > 0 ? $" (Arbeit: {e.Work})" : "")}").ToList();
        if (above.Count == 0)
        {
            return null;
        }

        var target = line[index].Level;
        var prompt = string.Join("\n",
        [
            "LEBENSLINIE",
            "Du hilfst einem Menschen, sein Lebensziel herunterzubrechen. Jede Stufe macht die darüber möglich.",
            "Seine Linie bisher:",
            .. above,
            $"Schlage das Ziel für die Stufe „{target.Name}“ vor, also was {target.Span} erreicht sein muss.",
            "Ein Satz, höchstens zwei. Konkret und prüfbar, mit seinen Worten. Erfinde keine Zahlen, die er nicht genannt hat.",
            "Schreibregeln: Du-Form vermeiden, als Zustand formulieren („Die Rücklage reicht für zwölf Monate.“). Keine Floskeln.",
            "Antworte nur als JSON: {\"goal\": \"…\"}",
        ]);
        try
        {
            var answer = await claude.AskJsonAsync(userId, prompt, ClaudeModel.Standard, 300, cancellationToken).ConfigureAwait(false);
            return LifelineRules.CheckSuggestion(answer["goal"] is JsonValue value && value.TryGetValue<string>(out var goal) ? goal : null);
        }
        catch (Exception error) when (error is ClaudeUnavailableException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public Task<CompassState> StateAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var row = await connection.QuerySingleOrDefaultAsync<(string? Area, string? Text, DateTime? OnboardedOn)>(new CommandDefinition(
                "select bottleneck_area, bottleneck_text, onboarded_on from compass where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var ratings = await connection.QueryAsync<(string Area, short Value)>(new CommandDefinition(
                "select area, value from area_ratings where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return new CompassState(row.Area, row.Text ?? "", row.OnboardedOn is { } day ? DateOnly.FromDateTime(day) : null, ratings.ToDictionary(r => r.Area, r => (int)r.Value));
        }, cancellationToken);

    /// <summary>One area as the bottleneck plus one sentence. An unknown area clears it.</summary>
    public Task<int> SaveBottleneckAsync(Guid userId, string? area, string? text, CancellationToken cancellationToken = default)
    {
        var known = ProjectRules.Areas.Any(a => a.Code == area) ? area : null;
        return database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into compass (user_id, bottleneck_area, bottleneck_text) values (@UserId, @Area, @Text)
            on conflict (user_id) do update set bottleneck_area = excluded.bottleneck_area, bottleneck_text = excluded.bottleneck_text
            """,
            new { UserId = userId, Area = known, Text = known is null ? "" : ProjectRules.Clean(text, 140) }, transaction, cancellationToken: cancellationToken)), cancellationToken);
    }

    /// <summary>Stores the ratings that are on the scale and belong to a known area. Everything else falls away.</summary>
    public Task<int> SaveRatingsAsync(Guid userId, IReadOnlyDictionary<string, int> ratings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ratings);
        return database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var saved = 0;
            foreach (var (area, value) in ratings.Where(r => CompassRules.LifeAreas.Any(a => a.Code == r.Key) && CompassRules.IsScaleValue(r.Value)))
            {
                saved += await connection.ExecuteAsync(new CommandDefinition(
                    """
                    insert into area_ratings (user_id, area, value) values (@UserId, @Area, @Value)
                    on conflict (user_id, area) do update set value = excluded.value, rated_at = now()
                    """,
                    new { UserId = userId, Area = area, Value = (short)value }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return saved;
        }, cancellationToken);
    }

    public Task<int> FinishOnboardingAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into compass (user_id, onboarded_on) values (@UserId, @Today) on conflict (user_id) do update set onboarded_on = excluded.onboarded_on",
            new { UserId = userId, Today = clock.Today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>
    /// What counts right now, as lines for Claude's prompts: the bottleneck, the goals of year, season and week,
    /// and the running challenge or, without one, the running season. Ratings are not part of it. The caller sends it through the pseudonymizer like everything else.
    /// </summary>
    public async Task<IReadOnlyList<string>> ContextLinesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var state = await StateAsync(userId, cancellationToken).ConfigureAwait(false);
        var line = await LifelineAsync(userId, cancellationToken).ConfigureAwait(false);
        var lines = new List<string>();
        if (state.BottleneckArea is not null)
        {
            lines.Add("Engpass: " + CompassRules.BottleneckLine(state.BottleneckArea, state.BottleneckText));
        }

        lines.AddRange(line.Where(e => e.Goal.Length > 0 && e.Level.Code is "year" or "season" or "week").Select(e => $"Ziel {e.Level.Name}: {e.Goal}"));
        // What the person took over from the big assessment. The self-ratings are not part of it.
        var bearing = await database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<(string? FocusArea, string FocusText, string ValuesText, string AsideText, string Derivation)?>(new CommandDefinition(
            "select focus_area, focus_text, values_text, aside_text, derivation from bearings where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (bearing is { } taken)
        {
            if (taken.FocusArea is { } focus)
            {
                lines.Add($"Persönlicher Fokus: {ProjectRules.AreaName(focus)}. {taken.FocusText}");
            }

            if (taken.ValuesText.Length > 0)
            {
                lines.Add("Werte: " + taken.ValuesText);
            }

            if (taken.AsideText.Length > 0)
            {
                lines.Add("Bewusst liegen lassen: " + taken.AsideText);
            }

            if (taken.Derivation.Length > 0)
            {
                lines.Add("Herleitung des Engpasses: " + taken.Derivation);
            }
        }

        // A running challenge stands for the season until it ends.
        var daily = await challenges.ContextLinesAsync(userId, cancellationToken).ConfigureAwait(false);
        lines.AddRange(daily.Count > 0 ? daily : await seasons.ContextLinesAsync(userId, cancellationToken).ConfigureAwait(false));
        return lines;
    }
}
