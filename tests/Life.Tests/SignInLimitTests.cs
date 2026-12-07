using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Life.Web.Auth;
using Life.Web.Security;

namespace Life.Tests;

[CollectionDefinition("limits")]
public sealed class LimitGroup : ICollectionFixture<AppFixture>;

/// <summary>The sign-in limit per address. Own database, because the test uses up the attempts of its address.</summary>
[Collection("limits")]
public sealed partial class SignInLimitTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [Fact]
    public void An_address_counts_whole_for_IPv4_and_by_its_slash_64_for_IPv6()
    {
        Assert.Equal([192, 0, 2, 7], RateLimiter.AddressPart(IPAddress.Parse("192.0.2.7")));
        Assert.Equal([192, 0, 2, 7], RateLimiter.AddressPart(IPAddress.Parse("::ffff:192.0.2.7")));
        Assert.Equal(RateLimiter.AddressPart(IPAddress.Parse("2001:db8:1:2::1")), RateLimiter.AddressPart(IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.NotEqual(RateLimiter.AddressPart(IPAddress.Parse("2001:db8:1:2::1")), RateLimiter.AddressPart(IPAddress.Parse("2001:db8:1:3::1")));
        Assert.Empty(RateLimiter.AddressPart(null));
    }

    [Fact]
    public async Task Sign_in_stops_after_twenty_attempts_from_one_address()
    {
        using var client = app.CreateClient();
        var page = await client.GetAsync(new Uri("/login", UriKind.Relative));
        var token = TokenPattern().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0];

        async Task<HttpStatusCode> AskAsync(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            request.Headers.Add("Origin", "https://localhost");
            request.Headers.Add("RequestVerificationToken", token);
            request.Headers.Add("Cookie", cookie);
            return (await client.SendAsync(request)).StatusCode;
        }

        for (var i = 0; i < PasskeyEndpoints.LoginAttempts; i++)
        {
            Assert.Equal(HttpStatusCode.OK, await AskAsync("/login/options"));
            Assert.Equal(HttpStatusCode.BadRequest, await AskAsync("/login/finish"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await AskAsync("/login/options"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await AskAsync("/login/finish"));
    }
}
