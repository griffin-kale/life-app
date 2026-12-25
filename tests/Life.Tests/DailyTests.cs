using Life.Web.Body;
using Life.Web.Rest;
using Life.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>The day sheet on Heute: movement, rest and sleep (Peter, 24.12.2026). Invented data only.</summary>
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
    public async Task Heute_shows_the_day_on_one_sheet_and_a_tick_can_be_taken_back()
    {
        var (userId, client) = await app.SignedInAsync("Testmensch");
        var (otherId, _) = await app.SignedInAsync("Zweiter Testmensch");
        await app.Factory.Services.GetRequiredService<QuietStore>().SetAsync(userId, true);
        var days = app.Factory.Services.GetRequiredService<DayRepository>();
        var before = await client.GetStringAsync(new Uri("/", UriKind.Relative));
        Assert.Contains("class=\"tasks day\"", before, StringComparison.Ordinal);
        Assert.DoesNotContain("Bewegt", before, StringComparison.Ordinal);

        Assert.True(await app.Factory.Services.GetRequiredService<BodyRepository>().LogCardioAsync(userId, "walk", 30));
        Assert.True(await app.Factory.Services.GetRequiredService<RestRepository>().LogAsync(userId, "silence", 600));
        Assert.True(await days.SaveNightAsync(userId, 430));
        Assert.False(await days.SaveNightAsync(userId, 10));

        var view = await days.TodayAsync(userId);
        Assert.True(view.Moved && view.Rested && view.Slept);
        var after = await client.GetStringAsync(new Uri("/", UriKind.Relative));
        Assert.Contains("Bewegt", after, StringComparison.Ordinal);
        Assert.Contains("7:10 Stunden", after, StringComparison.Ordinal);

        Assert.Equal(0, await days.UndoMoveAsync(otherId));
        Assert.Equal(0, await days.UndoRestAsync(otherId));
        Assert.Equal(1, await days.UndoMoveAsync(userId));
        Assert.Equal(1, await days.UndoRestAsync(userId));
        var undone = await days.TodayAsync(userId);
        Assert.False(undone.Moved || undone.Rested);
    }

    [Fact]
    public async Task Family_time_is_one_tick_a_day_of_the_own_person_with_the_rules_behind_it()
    {
        var (userId, client) = await app.SignedInAsync("Testmensch");
        var (otherId, _) = await app.SignedInAsync("Zweiter Testmensch");
        await app.Factory.Services.GetRequiredService<QuietStore>().SetAsync(userId, true);
        var days = app.Factory.Services.GetRequiredService<DayRepository>();
        Assert.Contains("aria-label=\"Familie abhaken\"", await client.GetStringAsync(new Uri("/", UriKind.Relative)), StringComparison.Ordinal);

        Assert.Equal(1, await days.LogFamilyAsync(userId));
        Assert.Equal(0, await days.LogFamilyAsync(userId));
        Assert.True((await days.TodayAsync(userId)).Family);
        Assert.False((await days.TodayAsync(userId)).Rested);
        Assert.False((await days.TodayAsync(otherId)).Family);
        Assert.Contains("aria-label=\"Familie zur&#xFC;cknehmen\"", (await client.GetStringAsync(new Uri("/", UriKind.Relative))).Replace("ü", "&#xFC;", StringComparison.Ordinal), StringComparison.Ordinal);

        Assert.Equal(0, await days.UndoFamilyAsync(otherId));
        Assert.Equal(1, await days.UndoFamilyAsync(userId));
        Assert.False((await days.TodayAsync(userId)).Family);
        Assert.Contains("Stopp hei", await client.GetStringAsync(new Uri("/family", UriKind.Relative)), StringComparison.Ordinal);
    }
}
