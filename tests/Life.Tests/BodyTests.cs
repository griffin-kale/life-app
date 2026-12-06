using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Bearings;
using Life.Web.Body;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed partial class BodyTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private BodyRepository Body => Service<BodyRepository>();

    private static readonly Dictionary<string, MuscleFeedback> NoFeedback = [];

    [Fact]
    public void Training_rules_follow_the_block_and_the_feedback()
    {
        var monday = new DateOnly(2026, 12, 7);
        int[] offsets = [0, 6, 7, 28, 35, -35];
        Assert.Equal([1, 1, 2, 5, 1, 1], offsets.Select(d => TrainingRules.BlockWeek(monday, monday.AddDays(d))));
        Assert.Equal(5, TrainingRules.BlockWeek(monday, monday.AddDays(-1)));
        int[] weeks = [1, 4, 5];
        Assert.Equal(["3 Wiederholungen vor Schluss", "0 bis 1 Wiederholung vor Schluss", "Entlastung, locker bleiben"], weeks.Select(TrainingRules.Effort));
        Assert.All(TrainingRules.Exercises.Where(e => e.Harder is not null), e => Assert.Equal(e.Muscle, TrainingRules.Find(e.Harder)!.Muscle));
        Assert.Equal(TrainingRules.Muscles.Select(m => m.Code), TrainingRules.Muscles.Select(m => TrainingRules.Find(TrainingRules.Start(monday).Choice[m.Code][0])!.Muscle));

        var plan = TrainingRules.Start(monday);
        var session = TrainingRules.Plan(plan, monday);
        Assert.Equal(7, session.Exercises.Count);
        var goblet = session.Exercises[0];
        Assert.Equal(("goblet", 2, 12, 90), (goblet.Code, goblet.Sets, goblet.TargetReps, goblet.RestSeconds));
        Assert.Equal(60, session.Exercises.Single(e => e.Muscle == "core").RestSeconds);
        // The deload halves the sets, never below one.
        Assert.Equal(1, TrainingRules.Plan(plan, monday.AddDays(28)).Exercises[0].Sets);
        Assert.Equal(1, TrainingRules.Plan(plan, monday.AddDays(28)).Exercises.Single(e => e.Muscle == "arms").Sets);

        // Reps are remembered and the next target is one more; at the upper end the harder variant takes the slot.
        var (next, hints) = TrainingRules.After(plan, monday, [new Result("goblet", [20, 20]), new Result("pushup", [8, 10, 0]), new Result("erfunden", [5])], NoFeedback);
        Assert.Equal(20, next.Reps["goblet"]);
        Assert.Equal(9, next.Reps["pushup"]);
        Assert.Equal(["goblet-pause", "split"], next.Choice["legs"]);
        Assert.Equal(["Goblet-Kniebeuge: obere Grenze erreicht. Nächstes Mal Goblet-Kniebeuge mit 3 Sekunden Pause unten."], hints);
        Assert.Equal(1, next.SessionNumber);
        Assert.Equal(["goblet", "split"], plan.Choice["legs"]);
        // The next session uses the other slot.
        Assert.Equal("split", TrainingRules.Plan(next, monday).Exercises[0].Code);
        Assert.Equal(10, TrainingRules.Plan(next with { SessionNumber = 2 }, monday).Exercises.Single(e => e.Muscle == "push").TargetReps);

        // Recovered with little pump: one more set, up to five. Still sore with a strong pump: one less. Weeks four and five keep the sets.
        var more = TrainingRules.After(plan, monday, [], new Dictionary<string, MuscleFeedback> { ["legs"] = new("low", "gone", "fine"), ["push"] = new("high", "still", "fine"), ["arms"] = new("medium", "none", null) }).Plan;
        Assert.Equal((3, 1, 2), (more.Volume["legs"], more.Volume["push"], more.Volume["arms"]));
        var capped = TrainingRules.After(plan with { Volume = new Dictionary<string, int>(plan.Volume) { ["legs"] = 5 } }, monday, [], new Dictionary<string, MuscleFeedback> { ["legs"] = new("low", "none", "fine") }).Plan;
        Assert.Equal(5, capped.Volume["legs"]);
        Assert.Equal(2, TrainingRules.After(plan, monday.AddDays(21), [], new Dictionary<string, MuscleFeedback> { ["legs"] = new("low", "none", "fine") }).Plan.Volume["legs"]);

        // Pain in the joints: one set less and a different exercise, with the advice to have it checked.
        var (hurt, hurtHints) = TrainingRules.After(plan, monday, [], new Dictionary<string, MuscleFeedback> { ["legs"] = new(null, null, "hurts") });
        Assert.Equal(1, hurt.Volume["legs"]);
        Assert.Equal(["lunge", "split"], hurt.Choice["legs"]);
        Assert.Contains("ärztlich abklären", hurtHints[0], StringComparison.Ordinal);

        var swapped = TrainingRules.Swap(plan, "core");
        Assert.Equal(["body-saw", "dead-bug"], swapped.Choice["core"]);
        Assert.Same(plan, TrainingRules.Swap(plan, "garden"));

        // A new block after five weeks: one set less than at the end, never below the start.
        var tired = plan with { Volume = new Dictionary<string, int>(plan.Volume) { ["legs"] = 4, ["arms"] = 1 } };
        Assert.Same(tired, TrainingRules.Refresh(tired, monday.AddDays(28)));
        var fresh = TrainingRules.Refresh(tired, monday.AddDays(35));
        Assert.Equal((monday.AddDays(35), 3, 1), (fresh.BlockStart, fresh.Volume["legs"], fresh.Volume["arms"]));

        // Missed sessions count back from yesterday over the plan's days, and stop at the first done one or the first session ever.
        var wednesday = monday.AddDays(9);
        Assert.Equal(0, TrainingRules.MissedInARow(3, [], wednesday, null));
        Assert.Equal(2, TrainingRules.MissedInARow(3, [monday.AddDays(2)], wednesday, monday));
        Assert.Equal(0, TrainingRules.MissedInARow(3, [monday.AddDays(7)], wednesday, monday));
        Assert.Equal(1, TrainingRules.MissedInARow(3, [], wednesday, monday.AddDays(5)));
        Assert.True(TrainingRules.IsTrainingDay(3, monday));
        Assert.False(TrainingRules.IsTrainingDay(2, monday));
    }

    [Fact]
    public void Food_rules_check_numbers_names_and_products()
    {
        Assert.True(FoodRules.IsEan("40084107"));
        Assert.True(FoodRules.IsEan("4008400402222"));
        Assert.False(FoodRules.IsEan("400840040222"[..11]));
        Assert.False(FoodRules.IsEan("4008400402222; drop table"));
        Assert.False(FoodRules.IsEan(null));
        Assert.Equal(128, FoodRules.ProteinGoal(null));
        Assert.Equal(120, FoodRules.ProteinGoal(75));
        Assert.Equal(75.5m, FoodRules.Weight(" 75,5 "));
        Assert.Null(FoodRules.Weight("20"));
        Assert.Null(FoodRules.Weight("schwer"));
        Assert.Equal(150, FoodRules.Grams("150"));
        Assert.Null(FoodRules.Grams("0"));
        int[] hours = [8, 12, 16, 19, 23];
        Assert.Equal(["breakfast", "lunch", "snack", "dinner", "snack"], hours.Select(h => FoodRules.MealFor(h * 60)));
        Assert.Equal("snack", FoodRules.MealOrDefault("brunch"));
        Assert.Equal("80 g", FoodRules.Range(80, 80.4m, "g"));
        Assert.Equal("70–90 g", FoodRules.Range(70, 90, "g"));

        var food = new Food("40084107", "Skyr", "Hof", 63, 11, 4, 0.2m, 150);
        Assert.Equal((94.5m, 16.5m, 6m, 0.3m), FoodRules.Portion(food, 150));
        Assert.Equal((null, 16.5m, null, null), FoodRules.Portion(food with { Kcal = null, Carbs = null, Fat = null }, 150));

        var product = FoodRules.CheckProduct("40084107", JsonNode.Parse("""{"status":1,"product":{"product_name":"Skyr natur","product_name_de":"","brands":"Hof, Andere","serving_quantity":"150","nutriments":{"energy-kcal_100g":63,"proteins_100g":"11","carbohydrates_100g":4000,"fat_100g":-1}}}""") as JsonObject);
        Assert.Equal(new Food("40084107", "Skyr natur", "Hof", 63, 11, null, null, 150), product);
        Assert.Null(FoodRules.CheckProduct("40084107", JsonNode.Parse("""{"status":0,"product":{"product_name":"Weg"}}""") as JsonObject));
        Assert.Null(FoodRules.CheckProduct("40084107", JsonNode.Parse("""{"product":{"product_name":"  "}}""") as JsonObject));
        Assert.Null(FoodRules.CheckProduct("123", JsonNode.Parse("""{"product":{"product_name":"Skyr"}}""") as JsonObject));

        var estimate = FoodRules.CheckEstimate(new JsonObject { ["name"] = "Rührei mit Brot", ["protein_from"] = 30, ["protein_to"] = 20, ["kcal_from"] = 500, ["kcal_to"] = 99999, ["vegetables"] = true }, "Eier");
        Assert.Equal(new MealEstimate("Rührei mit Brot", 30, 30, 500, 500, true), estimate);
        Assert.Equal(new MealEstimate("zwei Eier", 0, 0, 0, 0, false), FoodRules.CheckEstimate(new JsonObject { ["name"] = "[Person 1] kochte", ["vegetables"] = "ja" }, "zwei Eier"));
        Assert.Equal(new MealEstimate("zwei Eier", 0, 0, 0, 0, false), FoodRules.CheckEstimate(null, "zwei Eier"));
        Assert.Contains("Mahlzeit (oft diktiert):\nzwei Eier", FoodRules.EstimatePrompt("  zwei\n Eier "), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Training_is_stored_the_plan_moves_on_and_nobody_else_sees_it()
    {
        var (userId, _) = await app.SignedInAsync();
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        var today = Service<BerlinClock>().Today;
        var plan = await Body.PlanAsync(userId);
        Assert.Equal((3, 0), (plan.SessionsPerWeek, plan.SessionNumber));
        Assert.Equal(DayOfWeek.Monday, plan.BlockStart.DayOfWeek);

        Assert.Null(await Body.FinishStrengthAsync(userId, [new Result("goblet", [0, 0])], NoFeedback, 40, ""));
        Assert.Null(await Body.FinishStrengthAsync(userId, [new Result("erfunden", [10])], NoFeedback, 40, ""));
        var hints = await Body.FinishStrengthAsync(userId, [new Result("goblet", [20, 21, 999, -3]), new Result("pushup", [10])],
            new Dictionary<string, MuscleFeedback> { ["legs"] = new("low", "none", "fine"), ["push"] = new("bogus", "still", "hurts"), ["garden"] = new("low", "none", "fine") }, 4000, "  Gut\n gelaufen ");
        Assert.NotNull(hints);
        plan = await Body.PlanAsync(userId);
        Assert.Equal(1, plan.SessionNumber);
        Assert.Equal(3, plan.Volume["legs"]);
        Assert.Equal(1, plan.Volume["push"]);
        Assert.Equal("goblet-pause", plan.Choice["legs"][0]);
        // The mean of the sets done: 20, 21 and the capped 300.
        Assert.Equal(114, plan.Reps["goblet"]);
        var stored = await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<(string Kind, int Minutes, string Note, string Sets, string Feedback)>(
            "select kind, minutes, note, sets::text, feedback::text from workouts", transaction: transaction));
        Assert.Equal(("strength", 240, "Gut gelaufen"), (stored.Kind, stored.Minutes, stored.Note));
        Assert.Contains("[20, 21, 300, 0]", stored.Sets, StringComparison.Ordinal);
        Assert.DoesNotContain("garden", stored.Feedback, StringComparison.Ordinal);
        Assert.DoesNotContain("bogus", stored.Feedback, StringComparison.Ordinal);

        Assert.True(await Body.LogCardioAsync(userId, "zone2", 45));
        Assert.True(await Body.LogCardioAsync(userId, "intervals", 2));
        Assert.False(await Body.LogCardioAsync(userId, "strength", 30));
        Assert.Equal(1, await Body.SetSessionsAsync(userId, 4));
        Assert.Equal(0, await Body.SetSessionsAsync(userId, 7));
        var week = await Body.WeekAsync(userId);
        Assert.Equal((1, 4, 45, 1), (week.Strength, week.StrengthGoal, week.Zone2Minutes, week.Intervals));
        Assert.False(week.TrainingDayOpen);
        await Body.SwapAsync(userId, "core");
        Assert.Equal("body-saw", (await Body.PlanAsync(userId)).Choice["core"][1]);

        Assert.Equal((0, 3, 0, 0), (await Body.WeekAsync(strangerId)) is var other ? (other.Strength, other.StrengthGoal, other.Zone2Minutes, other.Intervals) : default);
        Assert.Equal(0, await Service<Database>().AsUserAsync(strangerId, (connection, transaction) => connection.ExecuteScalarAsync<int>("select count(*)::int from workouts", transaction: transaction)));

        // The rings know the training now.
        var rings = (await Service<RingRepository>().WeeksAsync(userId))[^1];
        Assert.Equal(["Kraft", "Zone 2", "Intervalle"], rings.Parts["body"].Select(p => p.Name));
        Assert.Equal((1, 4), (rings.Parts["body"][0].Actual, rings.Parts["body"][0].Goal));
        _ = today;
    }

    [Fact]
    public async Task Meals_by_sentence_and_by_barcode_count_protein_and_send_out_only_what_they_must()
    {
        var (userId, _) = await app.SignedInAsync();
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Erika Beispiel', 'person', 'manual')", new { UserId = userId }, transaction));
        await Body.SetWeightAsync(userId, 75);
        var seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            return new JsonObject { ["name"] = "Rührei mit Brot", ["protein_from"] = 25, ["protein_to"] = 35, ["kcal_from"] = 450, ["kcal_to"] = 600, ["vegetables"] = false };
        };
        app.Foods.Answer = ean => ean == "40084107" ? new Food(ean, "Skyr natur", "Hof", 63, 11, 4, 0.2m, 150) : null;
        try
        {
            Assert.Null(await Body.AddByTextAsync(userId, " ", "breakfast"));
            Assert.Equal("Rührei mit Brot", (await Body.AddByTextAsync(userId, "Rührei bei Erika Beispiel", "breakfast"))!.Name);
            Assert.Contains("[Person 1]", seen, StringComparison.Ordinal);
            Assert.DoesNotContain("Erika", seen, StringComparison.Ordinal);
            Assert.DoesNotContain("75", seen, StringComparison.Ordinal);
            Assert.DoesNotContain("120", seen, StringComparison.Ordinal);

            Assert.Equal("Eine Barcode-Nummer hat 8, 12, 13 oder 14 Ziffern.", await Body.AddByBarcodeAsync(userId, "12345", "", "snack"));
            Assert.DoesNotContain("12345", app.Foods.Asked);
            Assert.Equal(BodyRepository.NotFound, await Body.AddByBarcodeAsync(userId, "4008400402222", "", "snack"));
            Assert.Null(await Body.AddByBarcodeAsync(userId, "40084107", "", "snack"));
            // The second time the own cache answers; Open Food Facts is not asked again.
            var asked = app.Foods.Asked.Count;
            Assert.Null(await Body.AddByBarcodeAsync(userId, "40084107", "200", "lunch"));
            Assert.Equal(asked, app.Foods.Asked.Count);

            var day = await Body.FoodDayAsync(userId);
            Assert.Equal(3, day.Meals.Count);
            Assert.Equal(("Skyr natur (Hof)", 150m, 16.5m), (day.Meals[1].Name, day.Meals[1].Grams!.Value, day.Meals[1].Protein!.Value));
            Assert.Equal((200m, 22m), (day.Meals[2].Grams!.Value, day.Meals[2].Protein!.Value));
            Assert.Equal((63.5m, 73.5m, 120, 75m), (day.Protein, day.ProteinTo, day.ProteinGoal, day.Weight!.Value));

            // Claude down: the meal stays, by name and without numbers.
            app.Claude.Answer = _ => throw new HttpRequestException("internal 529");
            Assert.Equal(0, (await Body.AddByTextAsync(userId, "Ein Apfel", "snack"))!.Protein);
            Assert.Equal("Ein Apfel", (await Body.FoodDayAsync(userId)).Meals[^1].Name);

            var (strangerId, _) = await app.SignedInAsync("Fremde Person");
            Assert.Empty((await Body.FoodDayAsync(strangerId)).Meals);
            Assert.Equal(0, await Body.RemoveMealAsync(strangerId, day.Meals[0].Id));
            Assert.Equal(1, await Body.RemoveMealAsync(userId, day.Meals[0].Id));
            // The stranger's cache is their own: they ask Open Food Facts themselves.
            asked = app.Foods.Asked.Count;
            await Body.AddByBarcodeAsync(strangerId, "40084107", "", "snack");
            Assert.Equal(asked + 1, app.Foods.Asked.Count);

            // Five days with the protein goal close that part of the body ring; a day with a meal but too little does not.
            var rings = (await Service<RingRepository>().WeeksAsync(userId))[^1];
            Assert.Equal(("Tage mit Protein-Ziel", 0d), (rings.Parts["body"][^1].Name, rings.Parts["body"][^1].Actual));
        }
        finally
        {
            app.Claude.Answer = _ => [];
            app.Foods.Answer = _ => null;
        }
    }

    [Fact]
    public async Task The_body_pages_work_as_plain_forms()
    {
        var (userId, client) = await app.SignedInAsync();
        var page = await client.GetAsync("/training");
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var html = await page.Content.ReadAsStringAsync();
        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
            => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));

        Assert.Contains("Goblet-Kniebeuge", html, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(html, "name=\"reps_goblet\""));
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/body\"", await client.GetStringAsync("/leben"), StringComparison.Ordinal);

        Assert.Contains("Trag mindestens einen Satz ein.", await (await PostAsync("/training", ("minutes", "40"), ("joints", "fine"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        html = await (await PostAsync("/training", ("reps_goblet", "20"), ("reps_goblet", "20"), ("pump_legs", "low"), ("soreness_legs", "none"), ("joints", "fine"), ("minutes", "35"))).Content.ReadAsStringAsync();
        Assert.Contains("Gespeichert", html, StringComparison.Ordinal);
        Assert.Contains("obere Grenze erreicht", html, StringComparison.Ordinal);
        Assert.Equal(3, (await Body.PlanAsync(userId)).Volume["legs"]);

        await PostAsync("/body?handler=Cardio", ("kind", "zone2"), ("minutes", "30"));
        Assert.Contains("weight", await (await PostAsync("/body?handler=Weight", ("weight", "20"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await PostAsync("/body?handler=Weight", ("weight", "75"));
        html = await client.GetStringAsync("/body");
        Assert.Contains("1 von 3 Einheiten", html, StringComparison.Ordinal);
        Assert.Contains("30 Min Zone 2", html, StringComparison.Ordinal);
        Assert.Contains("0 g von 120 g", html, StringComparison.Ordinal);

        app.Foods.Answer = ean => new Food(ean, "Skyr natur", null, 63, 11, 4, 0.2m, null);
        try
        {
            Assert.Contains("Eine Barcode-Nummer hat", await (await PostAsync("/food?handler=Barcode", ("ean", "abc"), ("grams", ""), ("meal", "snack"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
            await PostAsync("/food?handler=Barcode", ("ean", "40084107"), ("grams", ""), ("meal", "snack"));
            html = await client.GetStringAsync("/food");
            Assert.Contains("Skyr natur", html, StringComparison.Ordinal);
            Assert.Contains("Snack · 100 g", html, StringComparison.Ordinal);
            Assert.Contains("Protein heute 11 g von 120 g", html, StringComparison.Ordinal);
        }
        finally
        {
            app.Foods.Answer = _ => null;
        }

        var (_, stranger) = await app.SignedInAsync("Fremde Person");
        Assert.DoesNotContain("Skyr", await stranger.GetStringAsync("/food"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync("/body")).StatusCode);
    }
}
