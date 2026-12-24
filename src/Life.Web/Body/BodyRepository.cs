using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Checkins;
using Life.Web.Claude;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;

namespace Life.Web.Body;

public sealed record Meal(Guid Id, string Kind, string Source, string Name, decimal? Grams, decimal? Kcal, decimal? KcalTo, decimal? Protein, decimal? ProteinTo, bool Vegetables);

public sealed record BodyWeek(int Strength, int StrengthGoal, int Zone2Minutes, int Intervals, int Missed, bool TrainingDayOpen);

public sealed record FoodDay(IReadOnlyList<Meal> Meals, decimal Protein, decimal ProteinTo, decimal Kcal, decimal KcalTo, int ProteinGoal, decimal? Weight);

/// <summary>
/// Training, meals and body weight of one person. Body values stay in Life: nothing here goes to Claude
/// except the sentence the person writes about a meal, and nothing goes to Open Food Facts except the barcode number.
/// </summary>
public sealed class BodyRepository(Database database, ClaudeClient claude, IFoodLookup foods, BerlinClock clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public const string NotFound = "Zu dieser Nummer kennt Open Food Facts nichts. Schreib die Mahlzeit als Satz.";

    /// <summary>The plan, started on first use and refreshed after week five of a block.</summary>
    public Task<TrainingPlan> PlanAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => LoadPlanAsync(connection, transaction, userId, cancellationToken), cancellationToken);

    public Task<int> SetSessionsAsync(Guid userId, int sessions, CancellationToken cancellationToken = default)
        => sessions is < 2 or > 4 ? Task.FromResult(0) : database.AsUserAsync(userId, async (connection, transaction) =>
        {
            await LoadPlanAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false);
            return await connection.ExecuteAsync(new CommandDefinition(
                "update training_plans set sessions_per_week = @Sessions, updated_at = now() where user_id = @UserId", new { UserId = userId, Sessions = (short)sessions }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }, cancellationToken);

    public Task SwapAsync(Guid userId, string? muscle, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var plan = await LoadPlanAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false);
            await SavePlanAsync(connection, transaction, userId, TrainingRules.Swap(plan, muscle), cancellationToken).ConfigureAwait(false);
            return 0;
        }, cancellationToken);

    /// <summary>Stores a strength session and adjusts the plan. Null when no set was done.</summary>
    public Task<IReadOnlyList<string>?> FinishStrengthAsync(Guid userId, IReadOnlyList<Result> results, IReadOnlyDictionary<string, MuscleFeedback> feedback, int minutes, string? note, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var clean = results.Where(r => TrainingRules.Find(r.Exercise) is not null).Take(20)
                .Select(r => new Result(r.Exercise, [.. r.Reps.Take(8).Select(x => Math.Clamp(x, 0, 300))])).ToList();
            if (!clean.Any(r => r.Reps.Any(x => x > 0)))
            {
                return (IReadOnlyList<string>?)null;
            }

            var said = feedback.Where(f => TrainingRules.Muscles.Any(m => m.Code == f.Key)).ToDictionary(f => f.Key, f => new MuscleFeedback(
                TrainingRules.Pump.Any(p => p.Code == f.Value.Pump) ? f.Value.Pump : null,
                TrainingRules.Soreness.Any(p => p.Code == f.Value.Soreness) ? f.Value.Soreness : null,
                TrainingRules.Joints.Any(p => p.Code == f.Value.Joints) ? f.Value.Joints : null));
            var today = clock.Today;
            var plan = await LoadPlanAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false);
            var (next, hints) = TrainingRules.After(plan, today, clean, said);
            await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into workouts (user_id, source, external_id, day, kind, minutes, sets, feedback, note)
                values (@UserId, 'life', @ExternalId, @Day, 'strength', @Minutes, @Sets::jsonb, @Feedback::jsonb, @Note)
                """,
                new
                {
                    UserId = userId,
                    ExternalId = Guid.NewGuid().ToString("N"),
                    Day = Date(today),
                    Minutes = Math.Clamp(minutes, 5, 240),
                    Sets = JsonSerializer.Serialize(clean, Json),
                    Feedback = JsonSerializer.Serialize(said, Json),
                    Note = ProjectRules.Clean(note, 1500),
                }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            await SavePlanAsync(connection, transaction, userId, next, cancellationToken).ConfigureAwait(false);
            return (IReadOnlyList<string>?)hints;
        }, cancellationToken);

    /// <summary>Zone 2, intervals, mobility or a walk (kept as "other"), with minutes. False for an unknown kind.</summary>
    public async Task<bool> LogCardioAsync(Guid userId, string? kind, int minutes, CancellationToken cancellationToken = default)
    {
        if (kind is not ("zone2" or "intervals" or "mobility" or "walk"))
        {
            return false;
        }

        var clean = Math.Clamp(minutes, 5, 240);
        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into workouts (user_id, source, external_id, day, kind, minutes, zone2_minutes) values (@UserId, 'life', @ExternalId, @Day, @Kind, @Minutes, @Zone2)",
            new { UserId = userId, ExternalId = Guid.NewGuid().ToString("N"), Day = Date(clock.Today), Kind = kind == "walk" ? "other" : kind, Minutes = clean, Zone2 = kind == "zone2" ? clean : (int?)null }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<BodyWeek> WeekAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var today = clock.Today;
            var monday = CheckinRules.DayFor("week", today);
            var plan = await LoadPlanAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false);
            var week = (await connection.QueryAsync<(string Kind, DateTime Day, int? Zone2)>(new CommandDefinition(
                "select kind, day, zone2_minutes from workouts where user_id = @UserId and day >= @Monday", new { UserId = userId, Monday = Date(monday) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            var strengthDays = (await connection.QueryAsync<DateTime>(new CommandDefinition(
                "select distinct day from workouts where user_id = @UserId and kind = 'strength' and day > @From", new { UserId = userId, From = Date(today.AddDays(-15)) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).Select(DateOnly.FromDateTime).ToHashSet();
            var first = await connection.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
                "select min(day) from workouts where user_id = @UserId and kind = 'strength'", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return new BodyWeek(
                week.Where(w => w.Kind == "strength").Select(w => w.Day).Distinct().Count(), plan.SessionsPerWeek,
                week.Sum(w => w.Zone2 ?? 0), week.Count(w => w.Kind == "intervals"),
                TrainingRules.MissedInARow(plan.SessionsPerWeek, strengthDays, today, first is { } day ? DateOnly.FromDateTime(day) : null),
                TrainingRules.IsTrainingDay(plan.SessionsPerWeek, today) && !strengthDays.Contains(today));
        }, cancellationToken);

    public Task<FoodDay> FoodDayAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var meals = (await connection.QueryAsync<Meal>(new CommandDefinition(
                """
                select id as Id, meal as Kind, source as Source, name as Name, grams as Grams, kcal as Kcal, kcal_to as KcalTo, protein as Protein, protein_to as ProteinTo, vegetables as Vegetables
                from meals where user_id = @UserId and day = @Day order by created_at
                """,
                new { UserId = userId, Day = Date(clock.Today) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            var weight = await connection.ExecuteScalarAsync<decimal?>(new CommandDefinition(
                "select weight_kg from body_settings where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return new FoodDay(meals, meals.Sum(m => m.Protein ?? 0), meals.Sum(m => m.ProteinTo ?? m.Protein ?? 0), meals.Sum(m => m.Kcal ?? 0), meals.Sum(m => m.KcalTo ?? m.Kcal ?? 0), FoodRules.ProteinGoal(weight), weight);
        }, cancellationToken);

    public Task<int> SetWeightAsync(Guid userId, decimal? weight, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into body_settings (user_id, weight_kg) values (@UserId, @Weight) on conflict (user_id) do update set weight_kg = excluded.weight_kg",
            new { UserId = userId, Weight = weight }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>A meal as a sentence: Claude estimates ranges. Without Claude the meal is kept by name, without numbers.</summary>
    public async Task<MealEstimate?> AddByTextAsync(Guid userId, string? text, string? meal, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(text, FoodRules.MaxMealText);
        if (clean.Length < 2)
        {
            return null;
        }

        MealEstimate estimate;
        try
        {
            estimate = FoodRules.CheckEstimate(await claude.AskJsonAsync(userId, FoodRules.EstimatePrompt(clean), ClaudeModel.Fast, 300, cancellationToken).ConfigureAwait(false), clean);
        }
        catch (Exception error) when (error is ClaudeUnavailableException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            estimate = new MealEstimate(ProjectRules.Clean(clean, 80), 0, 0, 0, 0, false);
        }

        await InsertMealAsync(userId, FoodRules.MealOrDefault(meal), "text", estimate.Name, null, estimate.Kcal, estimate.KcalTo, estimate.Protein, estimate.ProteinTo, null, null, estimate.Vegetables, cancellationToken).ConfigureAwait(false);
        return estimate;
    }

    /// <summary>A meal by barcode number and grams. The product comes from the own cache first, then from Open Food Facts. Returns an error sentence or null.</summary>
    public async Task<string?> AddByBarcodeAsync(Guid userId, string? ean, string? grams, string? meal, CancellationToken cancellationToken = default)
    {
        var number = (ean ?? "").Trim();
        if (!FoodRules.IsEan(number))
        {
            return "Eine Barcode-Nummer hat 8, 12, 13 oder 14 Ziffern.";
        }

        var food = await database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<Food>(new CommandDefinition(
            """
            select ean as Ean, name as Name, brand as Brand, kcal as Kcal, protein as Protein, carbs as Carbs, fat as Fat, portion_grams as PortionGrams
            from foods where user_id = @UserId and ean = @Ean and updated_at > now() - interval '90 days'
            """,
            new { UserId = userId, Ean = number }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (food is null)
        {
            food = await foods.FindAsync(number, cancellationToken).ConfigureAwait(false);
            if (food is null)
            {
                return NotFound;
            }

            await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                """
                insert into foods (user_id, ean, name, brand, kcal, protein, carbs, fat, portion_grams) values (@UserId, @Ean, @Name, @Brand, @Kcal, @Protein, @Carbs, @Fat, @PortionGrams)
                on conflict (user_id, ean) do update set name = excluded.name, brand = excluded.brand, kcal = excluded.kcal, protein = excluded.protein,
                  carbs = excluded.carbs, fat = excluded.fat, portion_grams = excluded.portion_grams, updated_at = now()
                """,
                new { UserId = userId, food.Ean, food.Name, food.Brand, food.Kcal, food.Protein, food.Carbs, food.Fat, food.PortionGrams }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        }

        var amount = FoodRules.Grams(grams) ?? food.PortionGrams ?? 100;
        var (kcal, protein, carbs, fat) = FoodRules.Portion(food, amount);
        await InsertMealAsync(userId, FoodRules.MealOrDefault(meal), "barcode", food.Brand is { } brand ? $"{food.Name} ({brand})" : food.Name, amount, kcal, kcal, protein, protein, carbs, fat, false, cancellationToken).ConfigureAwait(false);
        return null;
    }

    public Task<int> RemoveMealAsync(Guid userId, Guid mealId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from meals where id = @Id and user_id = @UserId", new { Id = mealId, UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    private Task<int> InsertMealAsync(Guid userId, string meal, string source, string name, decimal? grams, decimal? kcal, decimal? kcalTo, decimal? protein, decimal? proteinTo, decimal? carbs, decimal? fat, bool vegetables, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into meals (user_id, day, meal, source, name, grams, kcal, kcal_to, protein, protein_to, carbs, fat, vegetables)
            values (@UserId, @Day, @Meal, @Source, @Name, @Grams, @Kcal, @KcalTo, @Protein, @ProteinTo, @Carbs, @Fat, @Vegetables)
            """,
            new { UserId = userId, Day = Date(clock.Today), Meal = meal, Source = source, Name = ProjectRules.Clean(name, 160), Grams = grams, Kcal = kcal, KcalTo = kcalTo, Protein = protein, ProteinTo = proteinTo, Carbs = carbs, Fat = fat, Vegetables = vegetables },
            transaction, cancellationToken: cancellationToken)), cancellationToken);

    private async Task<TrainingPlan> LoadPlanAsync(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction, Guid userId, CancellationToken cancellationToken)
    {
        var monday = CheckinRules.DayFor("week", clock.Today);
        var row = await connection.QuerySingleOrDefaultAsync<(DateTime BlockStart, short Sessions, string Volume, string Choice, string Reps, int Number)?>(new CommandDefinition(
            "select block_start, sessions_per_week, volume::text, choice::text, reps::text, session_number from training_plans where user_id = @UserId for update",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var plan = row is { } found
            ? new TrainingPlan(DateOnly.FromDateTime(found.BlockStart), found.Sessions,
                ReadMap<int>(found.Volume), ReadChoice(found.Choice), ReadMap<int>(found.Reps), found.Number)
            : TrainingRules.Start(monday);
        var refreshed = TrainingRules.Refresh(plan, monday);
        if (row is null || refreshed != plan)
        {
            await SavePlanAsync(connection, transaction, userId, refreshed, cancellationToken).ConfigureAwait(false);
        }

        return refreshed;
    }

    private static Task<int> SavePlanAsync(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction, Guid userId, TrainingPlan plan, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into training_plans (user_id, block_start, sessions_per_week, volume, choice, reps, session_number)
            values (@UserId, @BlockStart, @Sessions, @Volume::jsonb, @Choice::jsonb, @Reps::jsonb, @Number)
            on conflict (user_id) do update set block_start = excluded.block_start, sessions_per_week = excluded.sessions_per_week, volume = excluded.volume,
              choice = excluded.choice, reps = excluded.reps, session_number = excluded.session_number, updated_at = now()
            """,
            new
            {
                UserId = userId,
                BlockStart = Date(plan.BlockStart),
                Sessions = (short)plan.SessionsPerWeek,
                Volume = JsonSerializer.Serialize(plan.Volume, Json),
                Choice = JsonSerializer.Serialize(plan.Choice, Json),
                Reps = JsonSerializer.Serialize(plan.Reps, Json),
                Number = plan.SessionNumber,
            }, transaction, cancellationToken: cancellationToken));

    /// <summary>Stored maps are read back through the rules: unknown muscles and exercises fall away, missing ones take the start values.</summary>
    private static Dictionary<string, T> ReadMap<T>(string json) => JsonSerializer.Deserialize<Dictionary<string, T>>(json, Json) ?? [];

    private static Dictionary<string, string[]> ReadChoice(string json)
    {
        var stored = JsonSerializer.Deserialize<Dictionary<string, string[]>>(json, Json) ?? [];
        var start = TrainingRules.Start(DateOnly.MinValue).Choice;
        return TrainingRules.Muscles.ToDictionary(m => m.Code, m => stored.TryGetValue(m.Code, out var slots) && slots.Length == 2 && slots.All(c => TrainingRules.Find(c)?.Muscle == m.Code) ? slots : start[m.Code]);
    }
}
