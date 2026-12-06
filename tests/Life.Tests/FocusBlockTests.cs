using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Seasons;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>Fixed focus blocks, the music test and focus standards of a challenge. Invented people only.</summary>
[Collection("app")]
public sealed partial class FocusBlockTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private static readonly Dictionary<string, string> MusicSha256 = new(StringComparer.Ordinal)
    {
        ["m01.m4a"] = "e10b102c52132b9e6e69a5172c43b5e0d8d140d013334ad02bfe2530a2f0c9da",
        ["m02.m4a"] = "b4aafda5f928f24071636d603445d95bf98ffd2942ca517cbdf70037646772fd",
        ["m03.m4a"] = "2c7810926156bc7a11f2ec2ab9992aa96696d8164f9c26d159d0f988bc481991",
        ["m04.m4a"] = "b7a2323e7bf24fa3e9197f1d1867c0fca615f016b3f8a8eb483e1a56c425a838",
        ["m05.m4a"] = "49c1e92d68f7c3b1d63f973e6e556a0e251562e19d238fbdccecbe9861dc49c2",
        ["m06.m4a"] = "ec56d7233e366b2aecc04d5982eeff7e696d940f4c2bd7283abc7669a791db3c",
        ["m07.m4a"] = "61ab27b94cb59cc28d9eb6de585b1f25d503c1b210f1f792a10e35d94cdb4390",
        ["m08.m4a"] = "5338afa49ea90c65a909f97ac891563c635c5ca4aa7ff164e6de97f5bd6f754f",
        ["m09.m4a"] = "a3eefdec48dd85c0fc55edb7e2cab3c95cea05c30ebb42aaaa146534df3f4359",
        ["m10.m4a"] = "6110f3b389add80cd82e25433006a5ba6998dc5d121e518b4f48b7cb83d048b1",
    };

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private FocusRepository Focus => Service<FocusRepository>();

    private DateOnly Today => Service<BerlinClock>().Today;

    private Task<T> As<T>(Guid userId, string sql, object? args = null)
        => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<T>(sql, args ?? new { UserId = userId }, transaction));

    /// <summary>Moves the start of the running block into the past, as if time had passed.</summary>
    private Task<int> AgeAsync(Guid userId, int minutes)
        => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "update focus_blocks set started_at = started_at - make_interval(mins => @Minutes) where user_id = @UserId and ended_at is null", new { UserId = userId, Minutes = minutes }, transaction));

    [Fact]
    public void Rules_count_phases_and_judge_the_music_test()
    {
        var start = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        Assert.Equal((BlockPhase.Focus, 3000), BlockRules.Phase(start, 50, 10, start));
        Assert.Equal((BlockPhase.Focus, 1), BlockRules.Phase(start, 50, 10, start.AddSeconds(2999)));
        Assert.Equal((BlockPhase.Break, 600), BlockRules.Phase(start, 50, 10, start.AddMinutes(50)));
        Assert.Equal((BlockPhase.Over, 0), BlockRules.Phase(start, 50, 10, start.AddMinutes(60)));
        Assert.Equal(20, BlockRules.FocusMinutes(start, 50, start.AddMinutes(20.9)));
        Assert.Equal(50, BlockRules.FocusMinutes(start, 50, start.AddMinutes(58)));
        Assert.True(BlockRules.LengthOk(90, 20));
        Assert.False(BlockRules.LengthOk(90, 10));

        Assert.Equal("classic", BlockRules.NextTestMusic([]));
        Assert.Equal("wave", BlockRules.NextTestMusic(["classic"]));
        Assert.Equal("silence", BlockRules.NextTestMusic(["classic", "wave", "noise"]));

        var monday = new DateOnly(2026, 12, 7);
        Assert.Equal(1, BlockRules.TestDay(monday, monday));
        Assert.True(BlockRules.TestRunning(monday, monday.AddDays(13)));
        Assert.False(BlockRules.TestRunning(monday, monday.AddDays(14)));

        (string, string?)[] few = [("classic", "flow"), ("classic", "flow"), ("classic", "okay"), ("wave", "flow")];
        Assert.Null(BlockRules.Evaluate(few, monday, monday.AddDays(3)).Best);
        (string, string?)[] clear = [.. few, ("wave", "stuck"), ("wave", "stuck"), ("silence", null)];
        var state = BlockRules.Evaluate(clear, monday, monday.AddDays(20));
        Assert.Equal("classic", state.Best);
        Assert.True(state.Over);
        Assert.Equal(14, state.Day);
        Assert.StartsWith("Ergebnis: Mit Klassik", state.Sentence, StringComparison.Ordinal);
        // Five of ten against four of ten in the flow: exactly ten points, the edge counts as clear.
        var edge = Enumerable.Repeat(("classic", (string?)"flow"), 5).Concat(Enumerable.Repeat(("classic", (string?)"okay"), 5))
            .Concat(Enumerable.Repeat(("wave", (string?)"flow"), 4)).Concat(Enumerable.Repeat(("wave", (string?)"okay"), 6));
        Assert.Equal("classic", BlockRules.Evaluate(edge, monday, monday).Best);
        var close = Enumerable.Repeat(("classic", (string?)"flow"), 5).Concat(Enumerable.Repeat(("classic", (string?)"okay"), 5))
            .Concat(Enumerable.Repeat(("wave", (string?)"flow"), 5)).Concat(Enumerable.Repeat(("wave", (string?)"okay"), 6));
        Assert.Contains("kein klarer Unterschied", BlockRules.Evaluate(close, monday, monday).Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_block_runs_once_ends_with_a_rating_and_a_forgotten_one_closes_itself()
    {
        var (userId, _) = await app.SignedInAsync();
        Assert.Equal("Diese Länge gibt es nicht.", await Focus.StartBlockAsync(userId, null, null, 50, 5, "classic", Today));
        Assert.Equal("Diese Musik gibt es nicht.", await Focus.StartBlockAsync(userId, null, null, 50, 10, "jazz", Today));
        Assert.Equal("Diese Aufgabe gibt es nicht.", await Focus.StartBlockAsync(userId, Guid.NewGuid(), null, 50, 10, "classic", Today));
        Assert.Null(await Focus.StartBlockAsync(userId, null, null, 50, 10, "wave", Today));
        Assert.Equal("Es läuft schon ein Fokus.", await Focus.StartBlockAsync(userId, null, null, 25, 5, "classic", Today));

        var running = await Focus.RunningAsync(userId);
        Assert.NotNull(running);
        Assert.True(running.IsBlock);
        Assert.Equal(("Fokus", "wave", 50, 10), (running.Title, running.Music, running.PlannedMinutes, running.BreakMinutes));

        // The stopwatch buttons leave a block alone.
        Assert.False(await Focus.PauseAsync(userId, pause: true));
        Assert.Null(await Focus.StopAsync(userId));

        await AgeAsync(userId, 20);
        Assert.False(await Focus.EndBlockAsync(userId, "great"));
        Assert.True(await Focus.EndBlockAsync(userId, "flow"));
        Assert.Equal((20, "flow"), await As<(int, string)>(userId, "select minutes, rating from focus_blocks where user_id = @UserId"));
        Assert.Null(await Focus.RunningAsync(userId));

        // Ended after the break is over: the end is the end of the break, the focus counts in full.
        Assert.Null(await Focus.StartBlockAsync(userId, null, null, 25, 5, "classic", Today));
        await AgeAsync(userId, 40);
        Assert.True(await Focus.EndBlockAsync(userId, null));
        Assert.Equal((25, 30), await As<(int, int)>(userId, "select minutes, (extract(epoch from ended_at - started_at) / 60)::int from focus_blocks where user_id = @UserId and music = 'classic'"));

        // Started, forgotten: an hour after the break the next start closes it with the planned minutes and no rating.
        Assert.Null(await Focus.StartBlockAsync(userId, null, null, 25, 5, "silence", Today));
        await AgeAsync(userId, 25 + 5 + 61);
        Assert.Null(await Focus.StartBlockAsync(userId, null, null, 25, 5, "noise", Today));
        Assert.Equal((25, (string?)null), await As<(int, string?)>(userId, "select minutes, rating from focus_blocks where user_id = @UserId and music = 'silence'"));
        Assert.Equal(1, await As<int>(userId, "select count(*)::int from focus_blocks where user_id = @UserId and ended_at is null"));
    }

    [Fact]
    public async Task The_music_test_takes_turns_and_ends_after_two_weeks()
    {
        var (userId, _) = await app.SignedInAsync();
        Assert.Null((await Focus.TestAsync(userId, Today)).State);
        await Focus.StartTestAsync(userId, Today);
        var picked = new List<string>();
        foreach (var rating in new[] { "flow", "okay", "stuck", "flow" })
        {
            Assert.Null(await Focus.StartBlockAsync(userId, null, null, 25, 5, "test", Today));
            picked.Add((await Focus.RunningAsync(userId))!.Music!);
            Assert.True((await Focus.RunningAsync(userId))!.MusicTest);
            Assert.True(await Focus.EndBlockAsync(userId, rating));
        }

        Assert.Equal(["classic", "wave", "silence", "classic"], picked);
        var (state, next) = await Focus.TestAsync(userId, Today);
        Assert.Equal("wave", next);
        Assert.Equal(2, state!.Rows.Single(r => r.Music == "classic").Blocks);

        // After 14 days "test" falls back to classic outside the test.
        Assert.Null(await Focus.StartBlockAsync(userId, null, null, 25, 5, "test", Today.AddDays(14)));
        Assert.Equal(("classic", false), ((await Focus.RunningAsync(userId))!.Music, (await Focus.RunningAsync(userId))!.MusicTest));
        await Focus.EndBlockAsync(userId, null);
        await Focus.EndTestAsync(userId);
        Assert.Null((await Focus.TestAsync(userId, Today)).State);
    }

    [Fact]
    public async Task Focus_standards_count_blocks_of_45_minutes()
    {
        var (userId, _) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync();
        var challenges = Service<ChallengeRepository>();
        await challenges.StartAsync(userId, "Dreißig Tage Fokus", 30, Today, ["Schreiben", "Lesen"], [true, false]);
        var challenge = (await challenges.OpenAsync(userId))!;
        var writing = challenge.Standards.Single(s => s.Name == "Schreiben");
        var reading = challenge.Standards.Single(s => s.Name == "Lesen");
        Assert.Equal(("focus", "check"), (writing.Kind, reading.Kind));
        Assert.Equal([(writing.Id, "Schreiben")], await Focus.FocusStandardsAsync(userId));
        Assert.Equal("Diesen Standard gibt es nicht.", await Focus.StartBlockAsync(userId, null, reading.Id, 50, 10, "classic", Today));
        Assert.Equal("Diesen Standard gibt es nicht.", await Focus.StartBlockAsync(stranger, null, writing.Id, 50, 10, "classic", Today));

        async Task<int> BlockAsync(int focus, int pause, int minutes)
        {
            Assert.Null(await Focus.StartBlockAsync(userId, null, writing.Id, focus, pause, "classic", Today));
            Assert.Equal("Schreiben", (await Focus.RunningAsync(userId))!.Title);
            await AgeAsync(userId, minutes);
            await Focus.EndBlockAsync(userId, "okay");
            return (await challenges.OpenAsync(userId))!.Marks.GetValueOrDefault((writing.Id, Today));
        }

        Assert.Equal(0, await BlockAsync(25, 5, 30));
        Assert.Equal(0, await BlockAsync(50, 10, 44));
        Assert.Equal(1, await BlockAsync(50, 10, 45));
        Assert.True(await challenges.MarkAsync(userId, writing.Id, 1));
        var marked = (await challenges.OpenAsync(userId))!;
        Assert.Equal((2, 1, 1), (marked.Marks[(writing.Id, Today)], marked.Hand[(writing.Id, Today)], marked.Phases[(writing.Id, Today)]));
        Assert.Equal(2, await BlockAsync(90, 20, 120));
        Assert.Equal(2, (await challenges.OpenAsync(userId))!.Phases[(writing.Id, Today)]);
    }

    [Fact]
    public async Task The_focus_page_starts_a_block_as_a_plain_form()
    {
        var (_, client) = await app.SignedInAsync();
        var page = await client.GetAsync(new Uri("/focus", UriKind.Relative));
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("value=\"50-10\" checked", html, StringComparison.Ordinal);
        Assert.Contains("Test starten", html, StringComparison.Ordinal);
        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string handler, params (string Key, string Value)[] fields)
            => client.PostAsync(new Uri("/focus?handler=" + handler, UriKind.Relative), new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

        Assert.Contains("Diese Länge gibt es nicht.", await (await PostAsync("Block", ("length", "50-x"), ("music", "classic"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("Block", ("length", "25-5"), ("music", "classic"))).StatusCode);
        var running = await client.GetAsync(new Uri("/focus", UriKind.Relative));
        html = await running.Content.ReadAsStringAsync();
        Assert.Contains("data-phase=\"focus\"", html, StringComparison.Ordinal);
        Assert.Contains("data-pieces=\"/music/m01.m4a,", html, StringComparison.Ordinal);
        Assert.Matches("<script src=\"/js/block.js\\?v=[^\"]+\" nonce=\"[^\"]+\">", html);
        Assert.Contains("media-src 'self'", running.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("Früher beenden", html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("End", ("rating", "flow"))).StatusCode);
        Assert.Contains("Fokus starten", await client.GetStringAsync(new Uri("/focus", UriKind.Relative)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_music_files_are_the_checked_ones()
    {
        using var client = app.CreateClient();
        Assert.Equal(10, MusicSha256.Count);
        foreach (var (file, sha) in MusicSha256)
        {
            var response = await client.GetAsync(new Uri("/music/" + file, UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("audio/mp4", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(sha, Convert.ToHexStringLower(SHA256.HashData(await response.Content.ReadAsByteArrayAsync())));
        }
    }
}
