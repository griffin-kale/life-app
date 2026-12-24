using System.Text.Encodings.Web;
using Life.Web.Pages;

namespace Life.Tests;

/// <summary>The parts of the look that are computed: how far a tile is filled, the sky of the hour, the area chart.</summary>
public sealed class LookTests
{
    [Theory]
    [InlineData(null, "f0")]
    [InlineData(0.0, "f0")]
    [InlineData(-1.0, "f0")]
    [InlineData(double.NaN, "f0")]
    [InlineData(0.004, "f5")]
    [InlineData(0.5, "f50")]
    [InlineData(0.99, "f95")]
    [InlineData(1.0, "f100")]
    [InlineData(3.0, "f100")]
    public void A_share_becomes_one_of_the_fixed_classes(double? share, string expected) => Assert.Equal(expected, Look.Fill(share));

    [Theory]
    [InlineData(0, "night")]
    [InlineData(299, "night")]
    [InlineData(300, "dawn")]
    [InlineData(600, "day")]
    [InlineData(1020, "dusk")]
    [InlineData(1260, "night")]
    public void The_sky_follows_the_hour(int minute, string sky) => Assert.Equal(sky, Look.Sky(minute));

    [Fact]
    public void The_chart_stays_in_its_frame_and_escapes_its_label()
    {
        using var writer = new StringWriter();
        Look.Area([0, 0.5, 2], "<Kompass>").WriteTo(writer, HtmlEncoder.Default);
        var svg = writer.ToString();
        Assert.Contains("d=\"M0 96C80 96 80 51 160 51C240 51 240 6 320 6V96H0z\"", svg, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"&lt;Kompass&gt;\"", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("style=", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void One_week_alone_draws_no_chart()
    {
        using var writer = new StringWriter();
        Look.Area([1], "x").WriteTo(writer, HtmlEncoder.Default);
        Assert.Empty(writer.ToString());
    }
}
