using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Bearings;
using Life.Web.Configuration;
using Life.Web.Whoop;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>WHOOP with invented answers only. No test talks to WHOOP.</summary>
[Collection("app")]
public sealed class WhoopTests(AppFixture app)
{
    private WhoopRepository Whoop => app.Factory.Services.GetRequiredService<WhoopRepository>();

    private Life.Web.Data.Database Database => app.Factory.Services.GetRequiredService<Life.Web.Data.Database>();

    /// <summary>Reads as the person, because row security holds even for the table owner.</summary>
    private Task<T> As<T>(Guid userId, string sql) => Database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<T>(sql, new { UserId = userId }, transaction));

    private static JsonObject Parse(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static JsonObject Sleep(string id, string end, long bedMinutes, long awakeMinutes, bool nap = false, string state = "SCORED", int performance = 90)
        => Parse($$$"""
            {"id":"{{{id}}}","end":"{{{end}}}","nap":{{{(nap ? "true" : "false")}}},"score_state":"{{{state}}}",
             "score":{"stage_summary":{"total_in_bed_time_milli":{{{bedMinutes * 60000}}},"total_awake_time_milli":{{{awakeMinutes * 60000}}}},"sleep_performance_percentage":{{{performance}}}}}
            """);

    private static JsonObject Recovery(string sleepId, int score)
        => Parse($$$"""{"sleep_id":"{{{sleepId}}}","created_at":"2026-12-01T06:00:00Z","score_state":"SCORED","score":{"recovery_score":{{{score}}} ,"resting_heart_rate":52,"hrv_rmssd_milli":61.27} }""");

    private static JsonObject Workout(string id, string start, string end, string sport, long zone2 = 0, long zone3 = 0, long zone4 = 0, long zone5 = 0)
        => Parse($$$"""
            {"id":"{{{id}}}","start":"{{{start}}}","end":"{{{end}}}","sport_name":"{{{sport}}}","score_state":"SCORED",
             "score":{"strain":11.24,"zone_durations":{"zone_two_milli":{{{zone2 * 60000}}},"zone_three_milli":{{{zone3 * 60000}}},"zone_four_milli":{{{zone4 * 60000}}},"zone_five_milli":{{{zone5 * 60000}}} } } }
            """);

    [Fact]
    public void Rules_read_nights_recovery_and_strain_by_Berlin_day()
    {
        JsonObject[] sleeps =
        [
            // Ends 06:30 Berlin on 2 December: 8 hours in bed, 30 minutes awake.
            Sleep("s1", "2026-12-02T05:30:00Z", 480, 30),
            // A nap the same day is no night.
            Sleep("nap", "2026-12-02T13:00:00Z", 600, 0, nap: true),
            // Not scored yet.
            Sleep("s2", "2026-12-03T05:30:00Z", 400, 0, state: "PENDING_SCORE"),
            // Out of range.
            Sleep("s3", "2026-12-04T05:30:00Z", 2000, 0),
            // Ends 23:30 UTC on 4 December, which is already 5 December in Berlin.
            Sleep("s4", "2026-12-04T23:30:00Z", 300, 0, performance: 140),
        ];
        JsonObject[] cycles = [Parse("""{"start":"2026-12-01T23:10:00Z","score":{"strain":13.47}}"""), Parse("""{"start":"2026-12-03T06:00:00Z","score":{"strain":40}}""")];
        var days = WhoopRules.Days(sleeps, [Recovery("s1", 71), Recovery("unknown", 120)], cycles);

        var second = Assert.Single(days, d => d.Day == new DateOnly(2026, 12, 2));
        Assert.Equal(450, second.SleepMinutes);
        Assert.Equal(90, second.SleepPerformance);
        Assert.Equal(71, second.Recovery);
        Assert.Equal(61.3m, second.Hrv);
        Assert.Equal(52, second.RestingHr);
        Assert.Equal(13.5m, second.Strain);
        Assert.DoesNotContain(days, d => d.Day == new DateOnly(2026, 12, 3) && d.SleepMinutes is not null);
        Assert.DoesNotContain(days, d => d.Day == new DateOnly(2026, 12, 4));
        var fifth = Assert.Single(days, d => d.Day == new DateOnly(2026, 12, 5));
        Assert.Equal(300, fifth.SleepMinutes);
        Assert.Null(fifth.SleepPerformance);
        Assert.Null(days.Single(d => d.Day == new DateOnly(2026, 12, 1)).Recovery);
    }

    [Fact]
    public void Rules_sort_workouts_and_warn_after_three_short_nights()
    {
        var units = WhoopRules.Workouts(
        [
            Workout("w1", "2026-12-01T17:00:00Z", "2026-12-01T17:45:00Z", "Running", zone2: 30, zone4: 8, zone5: 6),
            Workout("w2", "2026-12-02T17:00:00Z", "2026-12-02T18:00:00Z", "Weightlifting"),
            Workout("w3", "2026-12-03T17:00:00Z", "2026-12-03T17:40:00Z", "Cycling", zone2: 15, zone3: 10),
            Workout("w4", "2026-12-04T17:00:00Z", "2026-12-04T17:20:00Z", "Walking", zone2: 5),
            Workout("w5", "2026-12-04T17:00:00Z", "2026-12-04T16:00:00Z", "Broken"),
        ]);
        Assert.Equal(["intervals", "strength", "zone2", "other"], units.Select(u => u.Kind));
        Assert.Equal(45, units[0].Minutes);
        Assert.Equal(30, units[0].Zone2Minutes);
        Assert.Equal(11.2m, units[1].Strain);

        Assert.NotNull(WhoopRules.SleepWarning([380, 300, 389, 480]));
        Assert.Null(WhoopRules.SleepWarning([380, 300, 390]));
        Assert.Null(WhoopRules.SleepWarning([380, 300]));
        Assert.Null(WhoopRules.Tokens(Parse("""{"access_token":"a"}""")));
        Assert.Equal(3600, WhoopRules.Tokens(Parse("""{"access_token":"a","refresh_token":"r","expires_in":-5}"""))!.ExpiresInSeconds);
        Assert.Equal(82.4m, WhoopRules.Weight(Parse("""{"weight_kilogram":82.37}""")));
        Assert.Null(WhoopRules.Weight(Parse("""{"weight_kilogram":"82"}""")));
    }

    [Fact]
    public void Sealed_tokens_open_only_for_the_same_person_and_key()
    {
        var person = Guid.NewGuid();
        var box = WhoopRules.Seal("key-one", person, "invented-token");
        Assert.DoesNotContain("invented-token", Encoding.UTF8.GetString(box), StringComparison.Ordinal);
        Assert.Equal("invented-token", WhoopRules.Open("key-one", person, box));
        Assert.NotEqual(box, WhoopRules.Seal("key-one", person, "invented-token"));
        Assert.ThrowsAny<CryptographicException>(() => WhoopRules.Open("key-one", Guid.NewGuid(), box));
        Assert.ThrowsAny<CryptographicException>(() => WhoopRules.Open("key-two", person, box));
        box[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => WhoopRules.Open("key-one", person, box));
    }

    [Fact]
    public void Without_files_Life_hides_WHOOP_and_half_a_setup_stops_the_start()
    {
        var directory = Directory.CreateTempSubdirectory("life-whoop-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "db_app_connection"), "Host=localhost;Database=invented;Username=invented;Password=" + new string('a', 32));
            File.WriteAllText(Path.Combine(directory, "enrollment_code"), new string('b', 40));
            File.WriteAllText(Path.Combine(directory, "anthropic_api_key"), new string('c', 40));
            Assert.Null(SecretFiles.Load(directory).Whoop);

            File.WriteAllText(Path.Combine(directory, "whoop_client_id"), new string('d', 40));
            var error = Assert.Throws<InvalidOperationException>(() => SecretFiles.Load(directory));
            Assert.Contains("whoop_client_secret", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("dddd", error.Message, StringComparison.Ordinal);

            File.WriteAllText(Path.Combine(directory, "whoop_client_secret"), new string('e', 40));
            File.WriteAllText(Path.Combine(directory, "whoop_token_key"), new string('f', 40));
            var whoop = SecretFiles.Load(directory).Whoop;
            Assert.NotNull(whoop);
            Assert.DoesNotContain("eeee", whoop.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private async Task<(Guid UserId, HttpClient Client, string State)> StartAsync()
    {
        var (userId, client) = await app.SignedInAsync();
        var response = await client.GetAsync(new Uri("/whoop/start", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var target = response.Headers.Location!;
        Assert.Equal("https://api.prod.whoop.com/oauth/oauth2/auth", target.GetLeftPart(UriPartial.Path));
        var query = System.Web.HttpUtility.ParseQueryString(target.Query);
        Assert.Equal("https://localhost/whoop/callback", query["redirect_uri"]);
        Assert.Contains("offline", query["scope"], StringComparison.Ordinal);
        return (userId, client, query["state"]!);
    }

    private async Task<string> CallbackAsync(string? state, string code = "invented-code")
    {
        // The return from WHOOP comes without the session cookie.
        using var stranger = app.CreateClient();
        var response = await stranger.GetAsync(new Uri($"/whoop/callback?code={code}&state={Uri.EscapeDataString(state ?? "")}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private void AnswerWith(string access, Dictionary<string, JsonObject[]> records, decimal weight = 81.5m)
    {
        app.Whoop.Get = (path, token) =>
        {
            if (token != access)
            {
                return null;
            }

            if (path.StartsWith("/v2/user/measurement/body", StringComparison.Ordinal))
            {
                return new JsonObject { ["weight_kilogram"] = weight };
            }

            var key = records.Keys.FirstOrDefault(k => path.StartsWith(k + "?", StringComparison.Ordinal));
            return new JsonObject { ["records"] = new JsonArray([.. (key is null ? [] : records[key]).Select(r => (JsonNode)r.DeepClone())]) };
        };
    }

    [Fact]
    public async Task Linking_stores_sealed_tokens_and_the_state_works_once()
    {
        var (userId, client, state) = await StartAsync();
        app.Whoop.Exchange = code => code == "invented-code" ? new WhoopTokens("access-" + userId.ToString("N"), "refresh-" + userId.ToString("N"), 3600) : null;
        AnswerWith("access-" + userId.ToString("N"), []);

        Assert.Contains("WHOOP ist verbunden", await CallbackAsync(state), StringComparison.Ordinal);
        Assert.Equal("https://localhost/whoop/callback", app.Whoop.LastRedirectUri);
        Assert.Contains("nicht geklappt", await CallbackAsync(state), StringComparison.Ordinal);
        Assert.Contains("nicht geklappt", await CallbackAsync(null), StringComparison.Ordinal);

        var stored = await As<(byte[] Access, byte[] Refresh)>(userId, "select access_token, refresh_token from whoop_links where user_id = @UserId");
        Assert.DoesNotContain(userId.ToString("N"), Encoding.UTF8.GetString(stored.Access), StringComparison.Ordinal);
        Assert.DoesNotContain(userId.ToString("N"), Encoding.UTF8.GetString(stored.Refresh), StringComparison.Ordinal);
        Assert.Equal(0, await As<int>(userId, "select count(*)::int from oauth_states where user_id = @UserId"));

        var page = await client.GetStringAsync(new Uri("/body", UriKind.Relative));
        Assert.Contains("Jetzt abholen", page, StringComparison.Ordinal);
        Assert.DoesNotContain("WHOOP verbinden", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_old_state_or_a_refused_code_links_nothing()
    {
        var (userId, _, state) = await StartAsync();
        await As<int>(userId, "with aged as (update oauth_states set created_at = now() - interval '11 minutes' where user_id = @UserId returning 1) select count(*)::int from aged");
        app.Whoop.Exchange = _ => new WhoopTokens("a", "r", 3600);
        Assert.Contains("nicht geklappt", await CallbackAsync(state), StringComparison.Ordinal);

        var (other, _, fresh) = await StartAsync();
        app.Whoop.Exchange = _ => null;
        Assert.Contains("nicht geklappt", await CallbackAsync(fresh), StringComparison.Ordinal);
        Assert.Equal(0, await As<int>(userId, "select count(*)::int from whoop_links") + await As<int>(other, "select count(*)::int from whoop_links"));
    }

    [Fact]
    public async Task The_app_role_sees_neither_a_foreign_state_nor_foreign_body_values()
    {
        var (userId, _, state) = await StartAsync();
        var (stranger, _) = await app.SignedInAsync();
        var database = Database;
        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into body_days (user_id, day, sleep_minutes) values (@UserId, '2026-12-01', 400)", new { UserId = userId }, transaction));

        Assert.Equal(0, await database.AsUserAsync(stranger, (connection, transaction) => connection.ExecuteScalarAsync<int>(
            "select (select count(*) from oauth_states) + (select count(*) from body_days)", transaction: transaction)));
        Assert.Equal(0, await database.InContextAsync([(Life.Web.Data.DbContextKey.Worker, "whoop")], (connection, transaction) => connection.ExecuteScalarAsync<int>(
            "select (select count(*) from oauth_states) + (select count(*) from body_days)", transaction: transaction)));
        var wrongHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state + "x")));
        Assert.Equal(0, await database.InContextAsync([(Life.Web.Data.DbContextKey.OAuthState, wrongHex)], (connection, transaction) => connection.ExecuteAsync(
            "delete from oauth_states", transaction: transaction)));
    }

    [Fact]
    public async Task Sync_stores_days_workouts_and_weight_and_renews_the_token()
    {
        var (userId, client, state) = await StartAsync();
        var first = "access-one-" + userId.ToString("N");
        var second = "access-two-" + userId.ToString("N");
        app.Whoop.Exchange = _ => new WhoopTokens(first, "refresh-one-" + userId.ToString("N"), 3600);
        var today = app.Factory.Services.GetRequiredService<Life.Web.Security.BerlinClock>().Today;
        string End(int daysAgo) => today.AddDays(-daysAgo).ToDateTime(new TimeOnly(5, 0)).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        var records = new Dictionary<string, JsonObject[]>
        {
            ["/v2/activity/sleep"] = [Sleep("n0", End(0), 370, 10), Sleep("n1", End(1), 360, 20), Sleep("n2", End(2), 375, 0)],
            ["/v2/recovery"] = [Recovery("n0", 34)],
            ["/v2/activity/workout"] = [Workout("w-" + userId.ToString("N"), End(1), End(1).Replace("05:00", "05:50", StringComparison.Ordinal), "Running", zone2: 40)],
        };
        AnswerWith(first, records, 79.2m);
        await CallbackAsync(state);

        var status = await Whoop.StatusAsync(userId, today);
        Assert.True(status.Linked);
        Assert.Equal(360, status.Days[0].SleepMinutes);
        Assert.Equal(34, status.Days[0].Recovery);
        Assert.NotNull(status.Warning);
        Assert.Contains("start=", app.Whoop.Calls.Last(c => c.StartsWith("get /v2/activity/sleep", StringComparison.Ordinal)), StringComparison.Ordinal);

        Assert.Equal(("zone2", 50, 40), await As<(string, int, int)>(userId, "select kind, minutes, zone2_minutes from workouts where user_id = @UserId and source = 'whoop'"));
        Assert.Equal(79.2m, await As<decimal>(userId, "select weight_kg from body_settings where user_id = @UserId"));

        var page = await client.GetStringAsync(new Uri("/body", UriKind.Relative));
        Assert.Contains("Drei Nächte unter 6,5 Stunden", page, StringComparison.Ordinal);
        Assert.Contains("6 h 00 min", page, StringComparison.Ordinal);

        // Two hours later the token has run out: Life renews it once and stores the new one.
        app.Clock.Now = app.Clock.Now.AddHours(2);
        app.Whoop.Refresh = refresh => refresh == "refresh-one-" + userId.ToString("N") ? new WhoopTokens(second, "refresh-two-" + userId.ToString("N"), 3600) : null;
        AnswerWith(second, records, 79.2m);
        try
        {
            Assert.True(await Whoop.SyncAsync(userId));
            Assert.Equal(1, await As<int>(userId, "select count(*)::int from workouts where user_id = @UserId and source = 'whoop'"));
            Assert.Equal(3, await As<int>(userId, "select count(*)::int from body_days where user_id = @UserId"));

            // WHOOP refuses the next renewal: the link says so, the values stay.
            app.Clock.Now = app.Clock.Now.AddHours(2);
            Assert.False(await Whoop.SyncAsync(userId));
            Assert.Contains("verbinde WHOOP neu", (await Whoop.StatusAsync(userId, today)).SyncError, StringComparison.Ordinal);

            var rings = await app.Factory.Services.GetRequiredService<RingRepository>().WeeksAsync(userId);
            // The week of the measured nights, also when the moved clock already stands in the next week.
            Assert.Contains(rings.Single(r => r.Monday <= today && today < r.Monday.AddDays(7)).Parts["rest"], p => p.Name == "Nächte mit 7 Stunden" && p.Actual == 0);

            await Whoop.UnlinkAsync(userId);
            Assert.False((await Whoop.StatusAsync(userId, today)).Linked);
            Assert.Equal(3, await As<int>(userId, "select count(*)::int from body_days where user_id = @UserId"));
        }
        finally
        {
            app.Clock.Now = app.Clock.Now.AddHours(-4);
        }
    }
}
