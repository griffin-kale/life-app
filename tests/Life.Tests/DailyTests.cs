using System.Text.Encodings.Web;
using Life.Web.Body;
using Life.Web.Pages;
using Life.Web.Rest;
using Life.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>The three lenses on Heute: movement, rest and sleep (Peter, 24.12.2026). Invented data only.</summary>
[Collection("app")]
public sealed class DailyTests(AppFixture app)
{
    // 2027-01-04 is a Monday. Three sessions a week train on Monday, Wednesday and Friday.
    [Theory]
    [InlineData(4, 0, 0, "strength")]
    [InlineData(4, 3, 0, "walk")]
    [InlineData(5, 1, 0, "walk")]
    [InlineData(9, 3, 0, "intervals")]
    [InlineData(9, 3, 1, "walk")]
    [InlineData(10, 2, 0, "intervals")]
    public void The_plan_of_a_day(int day, int strength, int intervals, string expected)
        => Assert.Equal(expected, DailyRules.Plan(new DateOnly(2027, 1, day), 3, strength, intervals).Code);

    [Fact]
    public void The_ring_marks_the_days_themselves_not_a_count()
    {
        var monday = new DateOnly(2027, 1, 4);
        var marks = DailyRules.Marks(monday, [monday.AddDays(2), monday.AddDays(6), monday.AddDays(9)]);
        Assert.Equal([false, false, true, false, false, false, true], marks);
        using var writer = new StringWriter();
        Look.DayRing(marks).WriteTo(writer, HtmlEncoder.Default);
        Assert.Equal(7, writer.ToString().Split("<circle").Length - 1);
        Assert.Equal(2, writer.ToString().Split("class=\"on\"").Length - 1);
    }

    [Fact]
    public async Task Heute_shows_the_three_lenses_and_ticks_what_is_done()
    {
        var (userId, client) = await app.SignedInAsync("Testmensch");
        var (otherId, _) = await app.SignedInAsync("Zweiter Testmensch");
        await app.Factory.Services.GetRequiredService<QuietStore>().SetAsync(userId, true);
        var days = app.Factory.Services.GetRequiredService<DayRepository>();
        var before = await client.GetStringAsync(new Uri("/", UriKind.Relative));
        Assert.Equal(3, before.Split("<a class=\"lens").Length - 1);
        Assert.DoesNotContain("Bewegt", before, StringComparison.Ordinal);

        Assert.True(await app.Factory.Services.GetRequiredService<BodyRepository>().LogCardioAsync(userId, "walk", 30));
        Assert.True(await app.Factory.Services.GetRequiredService<RestRepository>().LogAsync(userId, "nsdr", 600));
        Assert.True(await days.SaveNightAsync(userId, 430));
        Assert.False(await days.SaveNightAsync(userId, 10));

        var view = await days.TodayAsync(userId);
        Assert.True(view.Moved && view.Rested);
        Assert.Equal(430, view.SleepMinutes);
        Assert.Single(view.SleepDays, d => d);
        var after = await client.GetStringAsync(new Uri("/", UriKind.Relative));
        Assert.Contains("Bewegt", after, StringComparison.Ordinal);
        Assert.Contains("7:10", after, StringComparison.Ordinal);

        var other = await days.TodayAsync(otherId);
        Assert.False(other.Moved || other.Rested);
        Assert.Null(other.SleepMinutes);
    }
}
