using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Html;

namespace Life.Web.Pages;

/// <summary>
/// The parts of the look "Linsen" (Peter, 24.12.2026) that need a value from the server: how high a tile is filled,
/// the ring of dots of a lens and the area chart. The Content-Security-Policy forbids style attributes, so a share becomes a class.
/// </summary>
public static class Look
{
    /// <summary>One tile. With a share it fills from the bottom; without one it stays plain.</summary>
    public sealed record Tile(string Href, string Icon, string Name, string Value, string? Note = null, double? Share = null);

    /// <summary>The class for a share in steps of five percent. A little is never shown as nothing, and nearly full never as full.</summary>
    public static string Fill(double? share)
    {
        if (share is not { } value || !double.IsFinite(value) || value <= 0)
        {
            return "f0";
        }

        var step = value >= 1 ? 100 : Math.Clamp((int)Math.Round(value * 20) * 5, 5, 95);
        return "f" + step.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>One lens. With a link it leads somewhere; the dots light up to the share.</summary>
    public sealed record Lens(string? Href, string Value, string Name, double Share, int Dots, string Label, string Unit = "", IReadOnlyList<bool>? Days = null, bool Large = false);

    /// <summary>How many dots of a ring light up. A little is never shown as nothing, and nearly full never as full.</summary>
    public static int Lit(double share, int dots)
    {
        if (!double.IsFinite(share) || share <= 0)
        {
            return 0;
        }

        return share >= 1 ? dots : Math.Clamp((int)Math.Round(share * dots), 1, dots - 1);
    }

    /// <summary>A ring of dots from the top, clockwise, drawn on the server.</summary>
    public static IHtmlContent Ring(double share, int dots)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(dots, 2);
        static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        var lit = Lit(share, dots);
        var size = dots > 60 ? "1.7" : dots > 45 ? "2.3" : "4";
        var svg = new StringBuilder("<svg viewBox=\"0 0 200 200\" aria-hidden=\"true\" focusable=\"false\">");
        for (var i = 0; i < dots; i++)
        {
            var angle = ((i + 0.5) / dots * 2 * Math.PI) - (Math.PI / 2);
            svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{N(100 + (80 * Math.Cos(angle)))}\" cy=\"{N(100 + (80 * Math.Sin(angle)))}\" r=\"{size}\"{(i < lit ? " class=\"on\"" : "")}/>");
        }

        return new HtmlString(svg.Append("</svg>").ToString());
    }

    /// <summary>One dot per day from Monday at the top, clockwise. Lit is a day that counted, so gaps stay visible.</summary>
    public static IHtmlContent DayRing(IReadOnlyList<bool> days)
    {
        ArgumentNullException.ThrowIfNull(days);
        static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        var svg = new StringBuilder("<svg viewBox=\"0 0 200 200\" aria-hidden=\"true\" focusable=\"false\">");
        for (var i = 0; i < days.Count; i++)
        {
            var angle = ((double)i / days.Count * 2 * Math.PI) - (Math.PI / 2);
            svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{N(100 + (80 * Math.Cos(angle)))}\" cy=\"{N(100 + (80 * Math.Sin(angle)))}\" r=\"5\"{(days[i] ? " class=\"on\"" : "")}/>");
        }

        return new HtmlString(svg.Append("</svg>").ToString());
    }

    /// <summary>An area chart from shares between 0 and 1, drawn on the server. The curve never leaves the range of its values.</summary>
    public static IHtmlContent Area(IReadOnlyList<double> shares, string label)
    {
        ArgumentNullException.ThrowIfNull(shares);
        const double width = 320, height = 96, top = 6;
        if (shares.Count < 2)
        {
            return HtmlString.Empty;
        }

        static string N(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
        double Y(int i) => height - (Math.Clamp(shares[i], 0, 1) * (height - top));
        double X(int i) => width * i / (shares.Count - 1);
        var path = new StringBuilder("M0 " + N(Y(0)));
        for (var i = 1; i < shares.Count; i++)
        {
            var middle = N((X(i - 1) + X(i)) / 2);
            path.Append(CultureInfo.InvariantCulture, $"C{middle} {N(Y(i - 1))} {middle} {N(Y(i))} {N(X(i))} {N(Y(i))}");
        }

        path.Append(CultureInfo.InvariantCulture, $"V{N(height)}H0z");
        return new HtmlString("<svg class=\"dune\" viewBox=\"0 0 320 96\" preserveAspectRatio=\"none\" role=\"img\" aria-label=\"" + System.Net.WebUtility.HtmlEncode(label)
            + "\"><defs><linearGradient id=\"dune\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop class=\"dune-a\" offset=\"0\"/><stop class=\"dune-b\" offset=\"1\"/></linearGradient></defs><path fill=\"url(#dune)\" d=\"" + path + "\"/></svg>");
    }
}
