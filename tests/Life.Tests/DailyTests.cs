using Life.Web.Body;
using Life.Web.Rest;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>The day: movement, rest and sleep (Peter, 24.12.2026). Invented data only.</summary>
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
    public async Task The_day_reads_movement_rest_and_sleep()
    {
        var (userId, _) = await app.SignedInAsync("Testmensch");
        var days = app.Factory.Services.GetRequiredService<DayRepository>();
        Assert.True(await app.Factory.Services.GetRequiredService<BodyRepository>().LogCardioAsync(userId, "walk", 30));
        Assert.True(await app.Factory.Services.GetRequiredService<RestRepository>().LogAsync(userId, "silence", 600));
        Assert.True(await days.SaveNightAsync(userId, 430));
        Assert.False(await days.SaveNightAsync(userId, 10));

        var view = await days.TodayAsync(userId);
        Assert.True(view.Moved && view.Rested && view.Slept);
    }
}
