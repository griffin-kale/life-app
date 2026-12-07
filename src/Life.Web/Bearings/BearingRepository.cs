using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Claude;
using Life.Web.Compass;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Seasons;

namespace Life.Web.Bearings;

public sealed record Assessment(Guid Id, int Stage, JsonObject Answers, Evaluation Evaluation, bool Evaluated, DateOnly Day);

public sealed record Bearing(string? FocusArea, string FocusText, string ValuesText, string AsideText, string Derivation);

/// <summary>
/// The big location assessment of one person. Answers are stored first, then Claude evaluates them; a failed call leaves the answers and can be repeated.
/// Taking a suggestion over reads it from the stored evaluation, never from the form.
/// </summary>
public sealed class BearingRepository(Database database, ClaudeClient claude, CompassRepository compass, SeasonRepository seasons)
{
    public const string Unavailable = "Claude ist gerade nicht erreichbar. Deine Antworten sind gespeichert, die Auswertung kannst du gleich nochmal anstoßen.";

    public Task<Bearing> BearingAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) => await connection.QuerySingleOrDefaultAsync<Bearing>(new CommandDefinition(
            "select focus_area as FocusArea, focus_text as FocusText, values_text as ValuesText, aside_text as AsideText, derivation as Derivation from bearings where user_id = @UserId",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) ?? new Bearing(null, "", "", "", ""), cancellationToken);

    /// <summary>The newest round of a stage, or null.</summary>
    public Task<Assessment?> LatestAsync(Guid userId, int stage, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var row = await connection.QueryFirstOrDefaultAsync<(Guid Id, short Stage, string Answers, string Summary, string Suggestions, bool Evaluated, DateTime CreatedAt)?>(new CommandDefinition(
                "select id, stage, answers::text, summary, suggestions::text, evaluated, created_at from assessments where user_id = @UserId and stage = @Stage order by created_at desc limit 1",
                new { UserId = userId, Stage = (short)stage }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (row is not { } found)
            {
                return null;
            }

            // The stored suggestions passed the check once; reading them through it again costs nothing and keeps a changed rule in force.
            var evaluation = BearingRules.CheckEvaluation(found.Stage, new JsonObject { ["summary"] = found.Summary, ["suggestions"] = JsonNode.Parse(found.Suggestions) });
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(found.CreatedAt, DateTimeKind.Utc)), TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")).DateTime);
            return (Assessment?)new Assessment(found.Id, found.Stage, (JsonObject)JsonNode.Parse(found.Answers)!, evaluation, found.Evaluated, day);
        }, cancellationToken);

    /// <summary>The stages the person went through at least once.</summary>
    public Task<IReadOnlySet<int>> DoneAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) => (IReadOnlySet<int>)(await connection.QueryAsync<short>(new CommandDefinition(
            "select distinct stage from assessments where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).Select(s => (int)s).ToHashSet(), cancellationToken);

    /// <summary>
    /// Stores the answers of a stage and evaluates them. Stage one also sets the self-ratings, the old ones move into the history.
    /// Null when the answers are not complete.
    /// </summary>
    public async Task<Assessment?> SubmitAsync(Guid userId, int stage, IReadOnlyDictionary<string, IReadOnlyList<string>> form, CancellationToken cancellationToken = default)
    {
        if (BearingRules.CheckAnswers(stage, form) is not { } answers)
        {
            return null;
        }

        var id = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            if (stage == 1)
            {
                // The ratings that stood until now go into the history under the day they were made, then the new ones replace them.
                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    insert into area_rating_history (user_id, rated_on, area, value)
                    select user_id, (rated_at at time zone 'Europe/Berlin')::date, area, value from area_ratings where user_id = @UserId
                    on conflict (user_id, rated_on, area) do update set value = excluded.value
                    """,
                    new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
                "insert into assessments (user_id, stage, answers) values (@UserId, @Stage, @Answers::jsonb) returning id",
                new { UserId = userId, Stage = (short)stage, Answers = answers.ToJsonString() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        if (stage == 1)
        {
            await compass.SaveRatingsAsync(userId, BearingRules.Ratings(answers), cancellationToken).ConfigureAwait(false);
        }

        await EvaluateAsync(userId, id, stage, answers, cancellationToken).ConfigureAwait(false);
        return await LatestAsync(userId, stage, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Evaluates the newest round of a stage again, for instance after Claude was down.</summary>
    public async Task<Assessment?> EvaluateAgainAsync(Guid userId, int stage, CancellationToken cancellationToken = default)
    {
        if (await LatestAsync(userId, stage, cancellationToken).ConfigureAwait(false) is not { } latest)
        {
            return null;
        }

        await EvaluateAsync(userId, latest.Id, stage, latest.Answers, cancellationToken).ConfigureAwait(false);
        return await LatestAsync(userId, stage, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes over one suggestion of the newest evaluation of a stage, chosen by its place in the list.
    /// Focus, values and aside land in the bearings; year and week on the lifeline; the bottleneck in the compass; a season goal in the running or planned season.
    /// </summary>
    public async Task<string?> TakeOverAsync(Guid userId, int stage, int index, CancellationToken cancellationToken = default)
    {
        if (await LatestAsync(userId, stage, cancellationToken).ConfigureAwait(false) is not { } latest || index < 0 || index >= latest.Evaluation.Suggestions.Count)
        {
            return "Diesen Vorschlag gibt es nicht mehr.";
        }

        var suggestion = latest.Evaluation.Suggestions[index];
        switch (suggestion.Kind)
        {
            case "focus":
                await SaveBearingAsync(userId, "focus", suggestion.Area, suggestion.Text, cancellationToken).ConfigureAwait(false);
                break;
            case "values":
                await SaveBearingAsync(userId, "values", null, suggestion.Text, cancellationToken).ConfigureAwait(false);
                break;
            case "aside":
                await SaveBearingAsync(userId, "aside", null, suggestion.Text, cancellationToken).ConfigureAwait(false);
                break;
            case "year" or "week":
                var line = await compass.LifelineAsync(userId, cancellationToken).ConfigureAwait(false);
                await compass.SaveLevelAsync(userId, suggestion.Kind, suggestion.Text, line.First(e => e.Level.Code == suggestion.Kind).Work, cancellationToken).ConfigureAwait(false);
                break;
            case "bottleneck":
                await compass.SaveBottleneckAsync(userId, suggestion.Area, suggestion.Text, cancellationToken).ConfigureAwait(false);
                if (suggestion.Derivation is { } derivation)
                {
                    await SaveBearingAsync(userId, "derivation", null, derivation, cancellationToken).ConfigureAwait(false);
                }

                break;
            case "season":
                if (await seasons.CurrentAsync(userId, cancellationToken).ConfigureAwait(false) is not { } season)
                {
                    return "Leg zuerst eine Saison an. Dann kannst du das Ziel übernehmen.";
                }

                try
                {
                    await seasons.AddGoalAsync(userId, season.Id, suggestion.Area, suggestion.Text, null, cancellationToken).ConfigureAwait(false);
                }
                catch (SeasonRuleException rule)
                {
                    return rule.Message;
                }

                break;
            default:
                return "Diesen Vorschlag gibt es nicht mehr.";
        }

        return null;
    }

    private async Task EvaluateAsync(Guid userId, Guid id, int stage, JsonObject answers, CancellationToken cancellationToken)
    {
        var context = await compass.ContextLinesAsync(userId, cancellationToken).ConfigureAwait(false);
        Evaluation evaluation;
        var evaluated = true;
        try
        {
            evaluation = BearingRules.CheckEvaluation(stage, await claude.AskJsonAsync(userId, BearingRules.Prompt(stage, context, BearingRules.AnswerLines(stage, answers)), ClaudeModel.Deep, 1400, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is ClaudeUnavailableException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            evaluation = new Evaluation(Unavailable, []);
            evaluated = false;
        }

        var suggestions = new JsonArray([.. evaluation.Suggestions.Select(s => (JsonNode)new JsonObject { ["kind"] = s.Kind, ["text"] = s.Text, ["area"] = s.Area, ["derivation"] = s.Derivation })]);
        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update assessments set summary = @Summary, suggestions = @Suggestions::jsonb, evaluated = @Evaluated where id = @Id and user_id = @UserId",
            new { Id = id, UserId = userId, evaluation.Summary, Suggestions = suggestions.ToJsonString(), Evaluated = evaluated }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes one part of the bearings. The statements are fixed; the part only picks one of them.</summary>
    private Task<int> SaveBearingAsync(Guid userId, string part, string? area, string text, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            part switch
            {
                "focus" => "insert into bearings (user_id, focus_area, focus_text) values (@UserId, @Area, @Text) on conflict (user_id) do update set focus_area = excluded.focus_area, focus_text = excluded.focus_text",
                "values" => "insert into bearings (user_id, values_text) values (@UserId, @Text) on conflict (user_id) do update set values_text = excluded.values_text",
                "aside" => "insert into bearings (user_id, aside_text) values (@UserId, @Text) on conflict (user_id) do update set aside_text = excluded.aside_text",
                "derivation" => "insert into bearings (user_id, derivation) values (@UserId, @Text) on conflict (user_id) do update set derivation = excluded.derivation",
                _ => throw new ArgumentOutOfRangeException(nameof(part)),
            },
            new { UserId = userId, Area = area, Text = text }, transaction, cancellationToken: cancellationToken)), cancellationToken);
}
