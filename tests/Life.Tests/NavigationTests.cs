using Life.Web.Pages;

namespace Life.Tests;

/// <summary>Every area stays findable (Peter, 8.12.2026): the sidebar on wide screens and the overview on Leben link to all of them. Invented data only.</summary>
[Collection("app")]
public sealed class NavigationTests(AppFixture app)
{
    [Theory]
    [InlineData("/", "/", true)]
    [InlineData("/plan", "/", false)]
    [InlineData("/body", "/body", true)]
    [InlineData("/training", "/body", true)]
    [InlineData("/money/pots", "/money", true)]
    [InlineData("/moneyx", "/money", false)]
    [InlineData("/lifeline/five", "/lifeline/year", true)]
    public void A_link_is_current_on_its_page_and_its_sub_pages(string path, string href, bool current)
    {
        var link = Navigation.Groups.SelectMany(g => g.Links).Single(l => l.Href == href);
        Assert.Equal(current, Navigation.IsCurrent(link, path));
    }

    [Fact]
    public async Task Every_area_is_in_the_sidebar_and_on_Leben()
    {
        var (_, client) = await app.SignedInAsync("Testmensch");
        var leben = await client.GetStringAsync(new Uri("/leben", UriKind.Relative));
        foreach (var link in Navigation.Groups.SelectMany(g => g.Links))
        {
            Assert.Contains("<a href=\"" + link.Href + "\"", leben, StringComparison.Ordinal);
        }

        foreach (var href in new[] { "/body", "/rest", "/money", "/people", "/calendar", "/rings", "/season", "/challenge", "/projects", "/coach", "/bearings", "/vault", "/settings" })
        {
            Assert.Contains("href=\"" + href + "\"", leben[leben.IndexOf("<main", StringComparison.Ordinal)..], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_search_on_every_page_goes_to_the_logbook()
    {
        var (_, client) = await app.SignedInAsync("Testmensch");
        var today = await client.GetStringAsync(new Uri("/", UriKind.Relative));
        Assert.Contains("<form class=\"side-search\" action=\"/log\" method=\"get\" role=\"search\">", today, StringComparison.Ordinal);
        Assert.Contains("<a class=\"icon-btn\" href=\"/log\" aria-label=\"Suchen\">", today, StringComparison.Ordinal);
    }
}
