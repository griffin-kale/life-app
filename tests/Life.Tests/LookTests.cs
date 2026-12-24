using System.Text.Encodings.Web;
using Life.Web.Pages;

namespace Life.Tests;

/// <summary>The parts of the look that are computed: how far a tile is filled, the dots of a lens, the area chart.</summary>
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
    [InlineData(0.0, 30, 0)]
    [InlineData(-1.0, 30, 0)]
    [InlineData(double.NaN, 30, 0)]
    [InlineData(0.001, 30, 1)]
    [InlineData(0.5, 30, 15)]
    [InlineData(0.999, 30, 29)]
    [InlineData(1.0, 30, 30)]
    [InlineData(4.0, 30, 30)]
    public void A_ring_lights_its_share_of_dots(double share, int dots, int lit) => Assert.Equal(lit, Look.Lit(share, dots));

    [Fact]
    public void A_ring_has_all_its_dots_and_no_style_attribute()
    {
        using var writer = new StringWriter();
        Look.Ring(0.5, 30).WriteTo(writer, HtmlEncoder.Default);
        var svg = writer.ToString();
        Assert.Equal(30, svg.Split("<circle").Length - 1);
        Assert.Equal(15, svg.Split("class=\"on\"").Length - 1);
        Assert.DoesNotContain("style=", svg, StringComparison.Ordinal);
    }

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
