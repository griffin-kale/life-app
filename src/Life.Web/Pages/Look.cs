using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Html;

namespace Life.Web.Pages;

/// <summary>
/// The parts of the look "Nachtblau und Sand" (Peter, 24.12.2026) that need a value from the server: how high a tile is filled,
/// which sky the hour has and the area chart. The Content-Security-Policy forbids style attributes, so a share becomes a class.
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

    /// <summary>Dawn until ten, day until five, dusk until nine, then night until five.</summary>
    public static string Sky(int minuteOfDay) => minuteOfDay switch
    {
        < 5 * 60 => "night",
        < 10 * 60 => "dawn",
        < 17 * 60 => "day",
        < 21 * 60 => "dusk",
        _ => "night",
    };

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
