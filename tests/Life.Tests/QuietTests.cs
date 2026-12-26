using Life.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>"Ruhig" (Peter, 24.12.2026): only the core stays visible, since 26.12.2026 everything else is listed under "Mehr". Invented data only.</summary>
[Collection("app")]
public sealed class QuietTests(AppFixture app)
{
    private static string Body(string html) => html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];

    private static Task<string> Get(HttpClient client, string path) => client.GetStringAsync(new Uri(path, UriKind.Relative));

    [Fact]
    public async Task Someone_new_sees_everything_and_quiet_moves_all_but_the_core_to_Mehr()
    {
        var (userId, client) = await app.SignedInAsync("Testmensch");
        var store = app.Factory.Services.GetRequiredService<QuietStore>();
        Assert.False(await store.IsOnAsync(userId));
        Assert.Contains("href=\"/body\"", await Get(client, "/"), StringComparison.Ordinal);

        await store.SetAsync(userId, true);
        var today = await Get(client, "/");
        var more = await Get(client, "/leben");
        foreach (var hidden in new[] { "/plan", "/body", "/money", "/people", "/calendar", "/rings", "/season", "/challenge", "/coach", "/bearings", "/notifications" })
        {
            Assert.DoesNotContain("href=\"" + hidden, today, StringComparison.Ordinal);
        }

        Assert.Contains("<h1 id=\"life-title\">Mehr</h1>", more, StringComparison.Ordinal);
        foreach (var group in Life.Web.Pages.Navigation.Groups.Skip(1))
        {
            foreach (var link in group.Links)
            {
                Assert.Contains("href=\"" + link.Href + "\"", Body(more), StringComparison.Ordinal);
            }
        }

        foreach (var kept in new[] { "/plan", "/days", "/week", "/morning", "/evening", "/focus", "/training", "/food", "/sleep", "/sunday" })
        {
            Assert.Contains("href=\"" + kept + "\"", Body(more), StringComparison.Ordinal);
        }
    }
}
