using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Dapper;
using Life.Migrator.Move;
using Npgsql;

namespace Life.Tests;

[CollectionDefinition("move")]
public sealed class MoveGroup : ICollectionFixture<AppFixture>;

/// <summary>
/// The move from the old Life into the new schema. The old database is built from OldSchema.sql and filled with invented data only.
/// Its own collection, because the move needs a fresh database.
/// </summary>
[Collection("move")]
public sealed class MoveTests(AppFixture app) : IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 12, 7);
    private readonly string oldDatabase = "life_old_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));

    private string OldConnection => new NpgsqlConnectionStringBuilder(AppFixture.AdminConnection) { Database = oldDatabase, Pooling = false }.ConnectionString;

    public async Task InitializeAsync()
    {
        await using (var admin = new NpgsqlConnection(AppFixture.AdminConnection))
        {
            await admin.OpenAsync();
            var statement = await admin.ExecuteScalarAsync<string>("select format('create database %I', @Name)", new { Name = oldDatabase });
            await admin.ExecuteAsync(statement!);
        }

        await using var old = new NpgsqlConnection(OldConnection);
        await old.OpenAsync();
        await old.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppFixture.RepositoryRoot, "tests", "Life.Tests", "OldSchema.sql")));
        await old.ExecuteAsync(Seed);
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(AppFixture.AdminConnection);
        await admin.OpenAsync();
        var statement = await admin.ExecuteScalarAsync<string>("select format('drop database if exists %I with (force)', @Name)", new { Name = oldDatabase });
        await admin.ExecuteAsync(statement!);
    }

    [Fact]
    public async Task The_move_takes_everything_over_once_and_the_app_shows_it()
    {
        await Assert.ThrowsAsync<MoveRefusedException>(() => Mover.RunAsync(OldConnection, app.OwnerConnection, commit: true, Today));

        var (userId, client) = await app.SignedInAsync("Erfundene Person");
        await using var admin = new NpgsqlConnection(app.AdminDatabaseConnection);
        await admin.ExecuteAsync("update setup_state set claimed_at = now(), owner_id = @UserId", new { UserId = userId });

        // A dry run counts the same and leaves nothing behind.
        var dry = await Mover.RunAsync(OldConnection, app.OwnerConnection, commit: false, Today);
        Assert.Equal(0, await admin.ExecuteScalarAsync<int>("select count(*) from items"));
        var report = await Mover.RunAsync(OldConnection, app.OwnerConnection, commit: true, Today);
        Assert.Equal(dry.Lines(), report.Lines());
        await Assert.ThrowsAsync<MoveRefusedException>(() => Mover.RunAsync(OldConnection, app.OwnerConnection, commit: true, Today));

        // Every row belongs to the person who enrolled.
        Assert.Equal(0, await admin.ExecuteScalarAsync<int>("select count(*) from items where user_id <> @UserId", new { UserId = userId }));

        // Items keep their ids; codes are English; the empty entry stays behind.
        Assert.Equal(4, report.Taken("items"));
        Assert.Equal(1, report.Left("items"));
        var today = await admin.QuerySingleAsync<(string Status, bool OnToday, int? TodayRank, string? Category, string? Pile, string? Owner, Guid? ProjectId, int? Effort)>(
            "select status, on_today, today_rank, category, pile, owner, project_id, effort_minutes from items where id = @Id", new { Id = ItemToday });
        Assert.Equal(("new", true, 1, "task", "now", "me"), (today.Status, today.OnToday, today.TodayRank, today.Category, today.Pile, today.Owner));
        Assert.NotNull(today.ProjectId);
        Assert.Equal(60, today.Effort);
        Assert.Equal(ItemToday, await admin.ExecuteScalarAsync<Guid>("select merged_into from items where id = @Id", new { Id = ItemMerged }));
        Assert.Equal("archived", await admin.ExecuteScalarAsync<string>("select status from items where text = 'An den Coach: erfundene Frage'"));
        Assert.Equal(1, report.Taken("corrections"));

        // Four active projects: three stay active, the fourth waits parked.
        Assert.Equal(3, await admin.ExecuteScalarAsync<int>("select count(*) from projects where status = 'active'"));
        Assert.Equal(1, report.Notes["Projekte geparkt, weil schon drei aktiv waren"]);

        // Names: manual and learned, never a duplicate.
        var names = (await admin.QueryAsync<(string Name, string Kind, string Origin)>("select name, kind, origin from protected_names where origin <> 'self' order by name")).ToList();
        Assert.Equal([("Alma Beispiel", "person", "manual"), ("Fantasiestadt", "place", "learned"), ("Musterwerk GmbH", "company", "manual")], names);

        // The season keeps all four goals; the limit of three is back on afterwards.
        Assert.Equal(4, report.Taken("season_goals"));
        Assert.Equal(1, report.Notes["Saisons mit mehr als drei Zielen"]);
        Assert.Equal((new DateTime(2026, 11, 16), new DateTime(2027, 2, 7)), await admin.QuerySingleAsync<(DateTime, DateTime)>("select starts_on, ends_on from seasons"));
        Assert.Equal("on_course", await admin.ExecuteScalarAsync<string>("select rating from routine_weeks"));
        Assert.Equal(0, await admin.ExecuteScalarAsync<int>("select count(*) from pg_trigger where tgname like '%\\_limit' and tgenabled <> 'O'"));

        // The first challenge had six standards: it moves whole and ended. The newer one with two stays open.
        var challenges = (await admin.QueryAsync<(string Name, DateTime? Ended, int Standards)>("""
            select c.name, c.ended_on, (select count(*)::int from challenge_standards s where s.challenge_id = c.id) from challenges c order by c.starts_on
            """)).ToList();
        Assert.Equal(("Die Hunderter", (DateTime?)Today.ToDateTime(TimeOnly.MinValue), 6), challenges[0]);
        Assert.Equal(("Kurzer Test", (DateTime?)null, 2), challenges[1]);
        Assert.Equal(1, report.Notes["Challenges beim Umzug beendet"]);
        var marks = (await admin.QueryAsync<(string Name, short Value)>("select s.name, m.value from challenge_marks m join challenge_standards s on s.id = m.standard_id order by s.name")).ToList();
        Assert.Equal([("Content", (short)2), ("Shop", (short)1)], marks);
        Assert.Equal(("body", "Zehn Minuten gehen", true), await admin.QuerySingleAsync<(string, string, bool)>("select area, text, done from challenge_life_tasks"));
        var day = await admin.QuerySingleAsync<(string Note, string[] Brakes, DateTime? Closed)>("select note, brakes, closed_at from challenge_days");
        Assert.Equal("Guter Tag", day.Note);
        Assert.Equal(["energy"], day.Brakes);
        Assert.NotNull(day.Closed);
        Assert.Equal(1, report.Taken("challenge_jokers"));

        // The focus block counts for the shop standard of the challenge running that day; the old stopwatch ended.
        Assert.Equal("Shop", await admin.ExecuteScalarAsync<string>("select s.name from focus_blocks f join challenge_standards s on s.id = f.standard_id"));
        Assert.Equal(0, await admin.ExecuteScalarAsync<int>("select count(*) from focus_blocks where ended_at is null"));
        Assert.Equal(("block", "wave", "flow", 52), await admin.QuerySingleAsync<(string, string, string, int)>("select kind, music, rating, minutes from focus_blocks where kind = 'block'"));

        // Check-ins in the new codes; the week lands on its Monday.
        var checkins = (await admin.QueryAsync<(string Kind, DateTime Day, string Answers)>("select kind, day, answers::text from checkins order by kind")).ToList();
        Assert.Equal(3, checkins.Count);
        var evening = JsonNode.Parse(checkins[0].Answers)!;
        Assert.Equal(3, evening["day"]!.GetValue<int>());
        Assert.Equal(["appointments", "brooding"], evening["drains"]!.AsArray().Select(d => d!.GetValue<string>()));
        Assert.Equal("Sonne", evening["good"]!.GetValue<string>());
        Assert.Equal("{\"recovery\": 4}", checkins[1].Answers);
        Assert.Equal(new DateTime(2026, 11, 30), checkins[2].Day);
        Assert.Equal("smaller", JsonNode.Parse(checkins[2].Answers)!["bottleneck"]!.GetValue<string>());

        // Body: impossible values become empty; workouts without a length stay behind.
        Assert.Null(await admin.ExecuteScalarAsync<decimal?>("select hrv from body_days"));
        Assert.Equal(82.5m, await admin.ExecuteScalarAsync<decimal>("select weight_kg from body_settings"));
        Assert.Equal(1, report.Left("workouts"));
        var workout = await admin.QuerySingleAsync<(string Kind, string Sets, string Feedback)>("select kind, sets::text, feedback::text from workouts");
        Assert.Equal("strength", workout.Kind);
        Assert.Equal("pushup", JsonNode.Parse(workout.Sets)![0]!["exercise"]!.GetValue<string>());
        Assert.Equal("high", JsonNode.Parse(workout.Feedback)!["push"]!["pump"]!.GetValue<string>());
        Assert.Equal(1, report.Taken("training_plans"));
        Assert.Equal(("dinner", "text"), await admin.QuerySingleAsync<(string, string)>("select meal, source from meals"));
        Assert.Equal(1, report.Taken("rest_sessions"));
        Assert.Equal(1, report.Left("rest_sessions"));
        Assert.Equal(1, report.Taken("foods"));

        // Money from the household goes to the person.
        Assert.Equal(("week", 0), await admin.QuerySingleAsync<(string, int)>("select kind, balance_cents from money_pots"));
        Assert.Equal(1, await admin.ExecuteScalarAsync<int>("select count(*) from money_bookings where pot_id is not null"));
        Assert.Equal((short)6, await admin.ExecuteScalarAsync<short>("select buffer_months from money_profile"));
        Assert.Equal("fixed", await admin.ExecuteScalarAsync<string>("select kind from money_items"));

        // People: rhythm on the next allowed step, contacts kept.
        Assert.Equal(("family", (short)7), await admin.QuerySingleAsync<(string, short)>("select circle, rhythm_days from people"));
        Assert.Equal("call", await admin.ExecuteScalarAsync<string>("select kind from contacts"));
        Assert.Equal(1, report.Notes["Notizen zu Menschen, die das neue Schema nicht kennt"]);
        Assert.Equal(1, report.Notes["Ideen „Zeit kaufen“, die das neue Schema nicht kennt"]);

        // Bearings, ratings on the five steps, compass, milestones, lifeline, assessment.
        Assert.Equal(("body", "Mehr schlafen", "Mut, Ruhe"), await admin.QuerySingleAsync<(string, string, string)>("select focus_area, focus_text, values_text from bearings"));
        var ratings = (await admin.QueryAsync<(string Area, short Value)>("select area, value from area_ratings order by area")).ToList();
        Assert.Equal([("body", (short)4), ("time", (short)8)], ratings);
        Assert.Equal(3, report.Taken("area_rating_history"));
        Assert.Equal(("money", "Zu wenig Rücklage", new DateTime(2026, 8, 1)), await admin.QuerySingleAsync<(string, string, DateTime)>("select bottleneck_area, bottleneck_text, onboarded_on from compass"));
        Assert.Equal("kraft1", await admin.ExecuteScalarAsync<string>("select code from milestones"));
        Assert.Equal("twenty", await admin.ExecuteScalarAsync<string>("select level from lifeline"));
        var assessment = await admin.QuerySingleAsync<(string Answers, string Suggestions, bool Evaluated)>("select answers::text, suggestions::text, evaluated from assessments");
        Assert.Equal(8, JsonNode.Parse(assessment.Answers)!["time"]!["value"]!.GetValue<int>());
        Assert.Equal("focus", JsonNode.Parse(assessment.Suggestions)![0]!["kind"]!.GetValue<string>());
        Assert.True(assessment.Evaluated);

        // Vault byte for byte, calendar, feedback, coach.
        Assert.Equal(VaultBlock, await admin.ExecuteScalarAsync<string>("select block from vault_blocks where id = @Id", new { Id = VaultBlockId }));
        Assert.Equal(600000, await admin.ExecuteScalarAsync<int>("select iterations from vaults"));
        Assert.Equal("family", await admin.ExecuteScalarAsync<string>("select kind from calendars"));
        Assert.Equal(("bug", "annoying"), await admin.QuerySingleAsync<(string, string)>("select kind, weight from feedback"));
        Assert.Equal(2, report.Taken("coach_messages"));
        Assert.Equal(1, report.Taken("coach_notes"));

        // Old sign-in keys, sessions and push subscriptions never move: Peter signs in with the passkey he enrolled.
        Assert.Equal(0, await admin.ExecuteScalarAsync<int>("select count(*) from passkeys"));

        // The report holds counts only.
        Assert.DoesNotContain(report.Lines(), line => line.Contains("Alma", StringComparison.Ordinal) || line.Contains("Sonne", StringComparison.Ordinal));

        foreach (var path in new[] { "/", "/challenge", "/season", "/compass", "/bearings", "/body", "/training", "/money", "/money/pots", "/people", "/rest", "/rings", "/log", "/coach", "/vault", "/projects", "/days", "/week", "/settings" })
        {
            var response = await client.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {response.StatusCode}");
        }
    }

    [Fact]
    public void Old_codes_become_the_new_ones()
    {
        Assert.Equal([2, 2, 4, 4, 6, 6, 8, 8, 10, 10], Enumerable.Range(1, 10).Select(v => MoveRules.Scale(v)!.Value));
        Assert.Null(MoveRules.Scale(0));
        Assert.Equal(60, MoveRules.Snap(45, [15, 60, 240]));
        Assert.Equal(7, MoveRules.Snap(10, [7, 14, 21, 30, 60, 90]));
        Assert.Equal(new DateOnly(2026, 11, 30), MoveRules.Monday(new DateOnly(2026, 12, 6)));
        Assert.Equal(new DateOnly(2026, 11, 30), MoveRules.Monday(new DateOnly(2026, 11, 30)));
        Assert.Null(MoveRules.Between("ab", 3, 10));
        Assert.Equal("abc", MoveRules.Clip("  abcdef ", 3));
        Assert.Equal(("people", "Mehr Zeit mit Freunden"), MoveRules.Bottleneck("Ziel: x\nEngpass: Menschen: Mehr Zeit mit Freunden"));
        Assert.Equal(("work", null), MoveRules.Bottleneck("Engpass: Arbeit"));
        Assert.Null(MoveRules.Bottleneck("kein Engpass hier"));
        Assert.Equal([("Erfundene Firma", "company"), ("Testort", "place"), ("Max Muster", "person")], MoveRules.Names("Firma: Erfundene Firma\n- Ort: Testort\nMax Muster: Vertrieb\nmax muster"));
        Assert.Equal(6, MoveRules.Standards(null).Count);
        Assert.Equal("check", MoveRules.Standards(JsonNode.Parse("""[{"key":"lesen","name":"Lesen","art":"haken"}]"""))[0].Kind);
        Assert.Null(MoveRules.Mark(0));
        Assert.Equal((short)2, MoveRules.Mark(5));
        Assert.Null(MoveRules.CheckinAnswers("morning", new JsonObject()));
        Assert.Equal(3, MoveRules.Number(JsonValue.Create(3.0)));
        Assert.Null(MoveRules.Number(JsonValue.Create(3.5)));
        Assert.Null(MoveRules.TrainingPlan(new JsonObject { ["blockStart"] = "kaputt" }));
        var plan = MoveRules.TrainingPlan(JsonNode.Parse("""{"blockStart":"2026-11-18","einheitenSoll":9,"volumen":{"beine":3},"wahl":{"druecken":["liegestuetz","kb-boden"]},"wdh":{"ausfall":12},"einheitNr":4}""")!.AsObject())!;
        Assert.Equal(new DateOnly(2026, 11, 16), plan.BlockStart);
        Assert.Equal(4, plan.SessionsPerWeek);
        Assert.Equal(3, JsonNode.Parse(plan.Volume)!["legs"]!.GetValue<int>());
        Assert.Equal("kb-floor", JsonNode.Parse(plan.Choice)!["push"]![1]!.GetValue<string>());
        Assert.Equal(12, JsonNode.Parse(plan.Reps)!["lunge"]!.GetValue<int>());
    }

    private static readonly Guid ItemToday = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid ItemMerged = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000002");
    private static readonly Guid VaultBlockId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001");
    private static readonly string VaultBlock = new('Q', 64);

    private static readonly string Seed = $$$"""
        insert into haushalte (id, name) values ('h1', 'Erfundener Haushalt');
        insert into nutzer (id, haushalt_id, name, gewicht_kg) values ('peter', 'h1', 'Erfunden', 82.5);
        insert into settings (key, value) values
          ('namen', 'Person: Alma Beispiel' || chr(10) || 'Firma: Musterwerk GmbH'),
          ('namen_auto:peter', 'Ort: Fantasiestadt' || chr(10) || 'Person: alma beispiel'),
          ('kontext:peter', 'Engpass: Geld: Zu wenig Rücklage' || chr(10) || 'Sonst etwas'),
          ('einrichten:peter', '{"fertig":"2026-08-01"}'),
          ('stand:peter', '{"baseline":{"tag":"2026-10-01","werte":{"zeit":7,"koerper":3}},"verlauf":[{"tag":"2026-08-01","werte":{"zeit":5}}],"fokus":{"bereich":"koerper","text":"Mehr schlafen"},"werte":"Mut, Ruhe"}'),
          ('meilensteine:peter', '{"kraft1":"2026-09-02","X":"kaputt"}');
        insert into projekte (user_id, name, status) values ('peter', 'Projekt Eins', 'aktiv'), ('peter', 'Projekt Zwei', 'aktiv'), ('peter', 'Projekt Drei', 'aktiv'), ('peter', 'Projekt Vier', 'aktiv');
        insert into items (id, user_id, text, status, kategorie, stapel, rang, heute_fest, wer, aufwand_min, projekt_id) values
          ('{{{ItemToday}}}', 'peter', 'Erfundene Aufgabe für heute', 'neu', 'aufgabe', 'jetzt', 1, true, 'ich', 45, 1);
        insert into items (id, user_id, text, status, merged_into) values ('{{{ItemMerged}}}', 'peter', 'Doppelt erfunden', 'sortiert', '{{{ItemToday}}}');
        insert into items (user_id, text, status, erledigt_at) values ('peter', 'Erledigt erfunden', 'erledigt', now());
        insert into items (user_id, text, an_coach) values ('peter', 'An den Coach: erfundene Frage', true);
        insert into items (user_id, text) values ('peter', '   ');
        insert into korrekturen (item_id, von, zu) values ('{{{ItemToday}}}', 'woche', 'jetzt');
        insert into saisons (user_id, start, ende, leitsatz) values ('peter', '2026-11-18', '2027-02-09', 'Erfundener Leitsatz');
        insert into saison_ziele (saison_id, user_id, bereich, titel, zielwert) values
          (1, 'peter', 'koerper', 'Zwölf Wochen erfunden trainieren', 24), (1, 'peter', 'geld', 'Erfundene Rücklage', 3),
          (1, 'peter', 'sozial', 'Erfundene Abende mit Freunden', 6), (1, 'peter', 'geschaeft', 'Erfundenes Geschäftsziel', 10);
        insert into hebel (ziel_id, user_id, titel, art) values (1, 'peter', 'Montag und Donnerstag trainieren', 'kalender');
        insert into hebel_wochen (hebel_id, user_id, montag, bewertung) values (1, 'peter', '2026-11-23', 'kurs');
        insert into hunderter (user_id, start, name) values ('peter', '2026-11-13', 'Die Hunderter');
        insert into hunderter (user_id, start, name, tage, joker, standards) values ('peter', '2026-12-01', 'Kurzer Test', 30, 3,
          '[{"key":"lesen","name":"Lesen","art":"haken"},{"key":"laufen","name":"Laufen","art":"haken"}]');
        insert into hunderter_joker (hunderter_id, user_id, tag) values (1, 'peter', '2026-11-15');
        insert into hunderter_tage (hunderter_id, user_id, tag, content, hand, leben, fazit, bremsen, abgeschlossen) values
          (1, 'peter', '2026-11-14', 2, '{"shop":1}', '[{"konto":"koerper","text":"Zehn Minuten gehen","erledigt":true},{"konto":"geld","text":"kurz"}]',
           'Guter Tag', '{Energie,Unbekannt}', true);
        insert into fokus_bloecke (user_id, titel, start, minuten, pause, musik, ende, bewertung, bereich) values
          ('peter', 'Erfundener Block', '2026-11-14 10:00:00+00', 50, 10, 'welle', '2026-11-14 10:52:00+00', 'fluss', 'shop');
        insert into fokus_bloecke (user_id, titel, start, minuten, pause, musik, stoppuhr) values ('peter', '', '2026-11-10 08:00:00+00', 0, 0, 'stille', true);
        insert into fokus_bloecke (user_id, titel, start, minuten, pause, musik, ende, stoppuhr) values ('peter', 'Neueste', '2026-12-01 08:00:00+00', 0, 0, 'stille', '2026-12-01 09:00:00+00', true);
        insert into checkins (user_id, art, tag, antworten) values
          ('peter', 'morgen', '2026-12-01', '{"erholung":{"wert":4}}'),
          ('peter', 'abend', '2026-12-01', '{"tag":{"wert":3},"kraft":{"auswahl":["Termine","Grübeln","Gibtsnicht"]},"plan":{"aufgabe":"x"},"gut":{"text":"Sonne"}}'),
          ('peter', 'woche', '2026-12-02', '{"who1":{"wert":3},"who2":{"wert":3},"who3":{"wert":3},"who4":{"wert":3},"who5":{"wert":3},"zeit":{"wert":2},"sozial":{"wert":2},"mental":{"wert":2},"koerper":{"wert":2},"geld":{"wert":2},"engpass":{"auswahl":["kleiner geworden"]}}');
        insert into coach_merken (user_id, text) values ('peter', 'Erfundene Notiz für den Coach');
        insert into coach_chat (user_id, tag, rolle, text, experte) values ('peter', '2026-12-01', 'ich', 'Erfundene Frage', false), ('peter', '2026-12-01', 'coach', 'Erfundene Antwort', true);
        insert into koerper_tage (user_id, tag, schlaf_min, erholung, hrv) values ('peter', '2026-12-01', 420, 66, 900);
        insert into trainings (user_id, quelle, extern_id, tag, dauer_min, art, saetze, feedback) values
          ('peter', 'life', 'e1', '2026-12-01', 35, 'kraft', '[{"uebung":"liegestuetz","wdh":[10,9]}]', '{"druecken":{"pump":"stark","kater":"weg","gelenke":"gut"}}'),
          ('peter', 'whoop', 'w1', '2026-12-02', null, 'zone2', null, null);
        insert into training_stand (user_id, stand) values ('peter', '{"blockStart":"2026-11-16","einheitenSoll":3,"volumen":{"beine":2},"wahl":{},"wdh":{},"einheitNr":2}');
        insert into mahlzeiten (user_id, tag, mahlzeit, quelle, name, kcal, kcal_bis) values ('peter', '2026-12-01', 'abend', 'foto', 'Erfundenes Essen', 600, 500);
        insert into ruhe (user_id, tag, art, dauer_sek) values ('peter', '2026-12-01', 'runter', 600), ('peter', '2026-12-01', 'atem', 30);
        insert into lebensmittel (ean, name, marke) values ('4000000000000', 'Erfundener Joghurt', 'Erfunden'), ('123', 'Kaputt', null);
        insert into geld_toepfe (haushalt_id, name, art, betrag_cent, stand_cent) values ('h1', 'Erfundene Woche', 'woche', 15000, -500);
        insert into geld_buchungen (haushalt_id, user_id, tag, cent, topf_id, was, quelle) values ('h1', 'peter', '2026-12-01', 1234, 1, 'Erfundener Einkauf', 'hand');
        insert into geld_posten (haushalt_id, art, name, cent) values ('h1', 'fest', 'Erfundene Miete', 80000);
        insert into geld_profil (haushalt_id, puffer_monate) values ('h1', 5);
        insert into personen (user_id, name, kreis, takt_tage, notiz) values ('peter', 'Alma Beispiel', 'familie', 10, 'erfunden');
        insert into kontakte (user_id, person_id, tag, art, minuten) values ('peter', 1, '2026-12-01', 'telefon', 20);
        insert into zeit_kaufen (user_id, was, stunden_monat) values ('peter', 'Erfundene Hilfe', 4);
        insert into standort (user_id, etappe, antworten, auswertung) values ('peter', 1, '{"zeit":{"wert":7,"text":"Viel los"}}',
          '{"zusammenfassung":"Kurz erfunden","vorschlaege":[{"art":"fokus","text":"Schlafen","bereich":"koerper"},{"art":"unbekannt","text":"x"}]}');
        insert into kalender (user_id, href, name, art) values ('peter', '/calendars/erfunden/familie/', 'Familie', 'familie');
        insert into rueckmeldungen (user_id, art, bereich, gewicht, text) values ('peter', 'fehler', 'Heute', 'nervt', 'Erfundener Fehler');
        insert into ablage (user_id, salz, iterationen, pass_block, wieder_block) values ('peter', '{{{new string('s', 24)}}}', 600000, '{{{new string('p', 48)}}}', '{{{new string('w', 48)}}}');
        insert into ablage_bloecke (id, user_id, block) values ('{{{VaultBlockId}}}', 'peter', '{{{VaultBlock}}}');
        insert into lebenslinie (user_id, stufe, ziel) values ('peter', 'zwanzig', 'Erfundenes Ziel in zwanzig Jahren');
        insert into credentials (id, public_key) values ('erfunden', '\x00');
        """;
}
