using Life.Web.Compass;
using Life.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>"Ruhig" (Peter, 24.12.2026): only Heute, Ziel, Projekte and Ablage stay visible. Invented data only.</summary>
[Collection("app")]
public sealed class QuietTests(AppFixture app)
{
    private static string Body(string html) => html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];

    private static Task<string> Get(HttpClient client, string path) => client.GetStringAsync(new Uri(path, UriKind.Relative));

    [Fact]
    public async Task Someone_new_sees_everything_and_quiet_hides_all_but_the_core()
    {
        var (userId, client) = await app.SignedInAsync("Testmensch");
        var store = app.Factory.Services.GetRequiredService<QuietStore>();
        Assert.False(await store.IsOnAsync(userId));
        Assert.Contains("href=\"/body\"", await Get(client, "/"), StringComparison.Ordinal);

        await store.SetAsync(userId, true);
        var today = await Get(client, "/");
        var goal = await Get(client, "/leben");
        foreach (var hidden in new[] { "/plan", "/body", "/rest", "/money", "/people", "/calendar", "/rings", "/season", "/challenge", "/coach", "/bearings", "/log?", "/notifications" })
        {
            Assert.DoesNotContain("href=\"" + hidden, today, StringComparison.Ordinal);
            Assert.DoesNotContain("href=\"" + hidden, goal, StringComparison.Ordinal);
        }

        Assert.Contains("Wochenziel setzen", Body(today), StringComparison.Ordinal);
        Assert.Contains("<h1 id=\"life-title\">Ziel</h1>", goal, StringComparison.Ordinal);
        foreach (var kept in new[] { "/lifeline/week", "/projects", "/vault", "/settings" })
        {
            Assert.Contains("href=\"" + kept + "\"", Body(goal), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Today_shows_the_goal_of_this_week_and_drops_an_old_one()
    {
        var (userId, client) = await app.SignedInAsync("Testmensch");
        await app.Factory.Services.GetRequiredService<QuietStore>().SetAsync(userId, true);
        var compass = app.Factory.Services.GetRequiredService<CompassRepository>();
        await compass.SaveLevelAsync(userId, "week", "Erfundenes Wochenziel", "");
        await compass.SaveLevelAsync(userId, "twenty", "Erfundenes Fernziel", "");

        var today = Body(await Get(client, "/"));
        Assert.Contains("Erfundenes Wochenziel", today, StringComparison.Ordinal);
        Assert.Contains("In 20 Jahren: Erfundenes Fernziel", today, StringComparison.Ordinal);

        var (week, twenty) = await compass.TodayGoalsAsync(userId, DateTimeOffset.UtcNow.AddDays(1));
        Assert.Null(week);
        Assert.Equal("Erfundenes Fernziel", twenty);
    }
}
