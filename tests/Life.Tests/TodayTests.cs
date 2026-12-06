using System.Net;
using System.Text.RegularExpressions;

namespace Life.Tests;

[Collection("app")]
public sealed partial class TodayTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private static async Task<string> TokenAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();
        var csrfCookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", csrfCookie);
        return TokenPattern().Match(html).Groups[1].Value;
    }

    [Fact]
    public async Task Without_a_session_every_page_leads_to_the_fixed_sign_in_page()
    {
        var client = app.CreateClient();
        foreach (var path in new[] { "/", "/capture", "/?returnUrl=https://evil.example" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/login", response.Headers.Location?.OriginalString);
        }
    }

    [Fact]
    public async Task Today_shows_only_date_list_and_the_done_line()
    {
        var (_, client) = await app.SignedInAsync();
        var token = await TokenAsync(client, "/capture");
        var added = await client.PostAsync("/capture", new FormUrlEncodedContent(new Dictionary<string, string> { ["text"] = "Laufen, 5 km", ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);

        var html = await client.GetStringAsync("/");
        Assert.Contains("Laufen, 5 km", html, StringComparison.Ordinal);
        Assert.DoesNotContain("erledigt", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Diese Woche", html, StringComparison.Ordinal);
        Assert.DoesNotContain("h heute", html, StringComparison.Ordinal);

        var id = Regex.Match(html, "name=\"id\" value=\"([0-9a-f-]{36})\"").Groups[1].Value;
        var done = await client.PostAsync("/?handler=Done", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = id, ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);

        html = await client.GetStringAsync("/");
        Assert.Contains("<summary>1 erledigt</summary>", html, StringComparison.Ordinal);
        Assert.Contains("Noch nichts für heute.", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_form_without_csrf_token_is_refused()
    {
        var (_, client) = await app.SignedInAsync();
        var response = await client.PostAsync("/capture", new FormUrlEncodedContent(new Dictionary<string, string> { ["text"] = "ohne Token" }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("ohne Token", await client.GetStringAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_person_never_sees_or_changes_another_persons_items()
    {
        var (_, anna) = await app.SignedInAsync("Anna Beispiel");
        var (_, ben) = await app.SignedInAsync("Ben Beispiel");
        var token = await TokenAsync(anna, "/capture");
        await anna.PostAsync("/capture", new FormUrlEncodedContent(new Dictionary<string, string> { ["text"] = "Nur für Anna", ["__RequestVerificationToken"] = token }));
        var id = Regex.Match(await anna.GetStringAsync("/"), "name=\"id\" value=\"([0-9a-f-]{36})\"").Groups[1].Value;

        Assert.DoesNotContain("Nur für Anna", await ben.GetStringAsync("/"), StringComparison.Ordinal);

        var benToken = await TokenAsync(ben, "/capture");
        await ben.PostAsync("/?handler=Done", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = id, ["__RequestVerificationToken"] = benToken }));
        Assert.Contains("Nur für Anna", await anna.GetStringAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_is_shown_as_text_never_as_markup()
    {
        var (_, client) = await app.SignedInAsync();
        var token = await TokenAsync(client, "/capture");
        await client.PostAsync("/capture", new FormUrlEncodedContent(new Dictionary<string, string> { ["text"] = "<script>alert(1)</script>\" onfocus=\"x", ["__RequestVerificationToken"] = token }));
        var html = await client.GetStringAsync("/");
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\" onfocus=\"x", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_and_oversized_text_is_rejected()
    {
        var (_, client) = await app.SignedInAsync();
        var token = await TokenAsync(client, "/capture");
        foreach (var text in new[] { "   ", new string('x', 4001) })
        {
            var response = await client.PostAsync("/capture", new FormUrlEncodedContent(new Dictionary<string, string> { ["text"] = text, ["__RequestVerificationToken"] = token }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("role=\"alert\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }
}
