using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Life.Web.Bearings;
using Life.Web.Rest;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>Rest sessions: rules, storage, the ring part and the page as plain forms. Invented people only.</summary>
[Collection("app")]
public sealed partial class RestTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<script type=\"application/json\" id=\"rest-scripts\">(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex ScriptsPattern();

    private RestRepository Rest => app.Factory.Services.GetRequiredService<RestRepository>();

    [Fact]
    public void Scripts_lead_through_breath_body_and_evening()
    {
        Assert.Equal(["silence", "breath", "nsdr", "wimhof", "winddown"], RestRules.Templates.Select(t => t.Kind));
        Assert.Empty(RestRules.Script("silence", 10));
        Assert.Empty(RestRules.Script("wimhof", 12));

        var breath = RestRules.Script("breath", 5);
        Assert.Equal([1, 25, 150, 270], breath.Select(c => c.Second));
        Assert.StartsWith("Gleich ist es vorbei", breath[^1].Text, StringComparison.Ordinal);
        Assert.Equal([150, 300, 450, 600, 750, 900, 1050], RestRules.Script("breath", 20).Where(c => c.Second is >= 150 and < 1140).Select(c => c.Second));

        var nsdr = RestRules.Script("nsdr", 10);
        var body = nsdr.Where(c => c.Text.StartsWith("Wandere", StringComparison.Ordinal)).ToList();
        Assert.Equal(16, body.Count);
        Assert.Equal(150, body[0].Second);
        Assert.True(body[^1].Second < 600 - 120);
        Assert.Equal(nsdr.Select(c => c.Second).Order(), nsdr.Select(c => c.Second));
        Assert.Contains("den ganzen Körper auf einmal", body[^1].Text, StringComparison.Ordinal);

        Assert.Equal([1, 60, 300, 465], RestRules.Script("winddown", 8).Select(c => c.Second));

        var pace = RestRules.Find("winddown")!.Pace!.Value;
        Assert.Equal("in", RestRules.Breath(pace, 0).Phase);
        Assert.Equal(("after", 0.5), RestRules.Breath(pace, 2.5));
        Assert.Equal("out", RestRules.Breath(pace, 4).Phase);
        Assert.Equal(("in", 0.0), RestRules.Breath(pace, 9));
        Assert.Equal(1800, RestRules.Longest(RestRules.Find("silence")!));
        Assert.Equal(3600, RestRules.Longest(RestRules.Find("wimhof")!));
        Assert.Equal(3, RestRules.WimHofRules.Count);
    }

    [Fact]
    public async Task Sessions_count_from_a_minute_stay_with_the_person_and_fill_the_rest_ring()
    {
        var (userId, _) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync();
        Assert.False(await Rest.LogAsync(userId, "silence", 59));
        Assert.False(await Rest.LogAsync(userId, "yoga", 600));
        Assert.False(await Rest.LogAsync(userId, "silence", 1801));
        Assert.True(await Rest.LogAsync(userId, "silence", 1800));
        Assert.True(await Rest.LogAsync(userId, "breath", 290));
        Assert.Equal(new RestWeek(35, 1), await Rest.WeekAsync(userId));
        Assert.Equal(new RestWeek(0, 0), await Rest.WeekAsync(stranger));

        var rings = await app.Factory.Services.GetRequiredService<RingRepository>().WeeksAsync(userId);
        var today = app.Factory.Services.GetRequiredService<Life.Web.Security.BerlinClock>().Today;
        var part = rings.Single(r => r.Monday <= today && today < r.Monday.AddDays(7)).Parts["rest"].Single(p => p.Name == "Ruhe");
        Assert.Equal((35.0, 60.0), (part.Actual, part.Goal));
    }

    [Fact]
    public async Task The_rest_page_works_as_plain_forms()
    {
        var (_, client) = await app.SignedInAsync();
        var page = await client.GetAsync(new Uri("/rest", UriKind.Relative));
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Equal(5, Regex.Count(html, "class=\"capture rest-card\""));
        Assert.Equal(3, Regex.Count(html, "name=\"rule\\d\" required"));
        Assert.Matches("<script src=\"/js/rest.js\\?v=[^\"]+\" nonce=\"[^\"]+\">", html);
        Assert.Contains("data-pace=\"2,1,6\"", html, StringComparison.Ordinal);

        // The cues reach the page as data that cannot close the script element.
        var json = ScriptsPattern().Match(html).Groups[1].Value;
        Assert.DoesNotContain("<", json, StringComparison.Ordinal);
        using var scripts = JsonDocument.Parse(json);
        Assert.Equal(RestRules.Script("nsdr", 20).Count, scripts.RootElement.GetProperty("nsdr").GetProperty("20").GetArrayLength());

        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string handler, params (string Key, string Value)[] fields)
            => client.PostAsync(new Uri("/rest?handler=" + handler, UriKind.Relative), new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

        Assert.Contains("Unter einer Minute", await (await PostAsync("Log", ("kind", "breath"), ("seconds", "30"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var logged = await PostAsync("Log", ("kind", "winddown"), ("seconds", "480"));
        Assert.Equal(HttpStatusCode.Redirect, logged.StatusCode);
        Assert.Equal("/rest?done=winddown", logged.Headers.Location!.OriginalString);
        var done = await client.GetStringAsync(new Uri("/rest?done=winddown", UriKind.Relative));
        Assert.Contains("Die Minuten sind festgehalten.", done, StringComparison.Ordinal);
        Assert.Contains("href=\"/evening\"", done, StringComparison.Ordinal);
        Assert.Contains("Diese Woche 8 Min. an 1 Tag", done, StringComparison.Ordinal);
        Assert.DoesNotContain("festgehalten", await client.GetStringAsync(new Uri("/rest?done=evil", UriKind.Relative)), StringComparison.Ordinal);

        Assert.Contains("mindestens eine Minute", await (await PostAsync("Add", ("kind", "nsdr"), ("minutes", "0"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("Add", ("kind", "nsdr"), ("minutes", "20"))).StatusCode);
        Assert.Contains("28 Min. an 1 Tag", await client.GetStringAsync(new Uri("/body", UriKind.Relative)), StringComparison.Ordinal);
    }
}
