using Microsoft.AspNetCore.Html;

namespace Life.Web.Pages;

/// <summary>
/// Where every area lives (Peter, 8.12.2026): the iPhone has Heute · Plan · Leben at the bottom, the wide screen a sidebar
/// with every area one click away. One list feeds the sidebar and the overview on Leben, so nothing goes missing again.
/// </summary>
public static class Navigation
{
    public sealed record Link(string Href, string Name, string Icon, params string[] Also);

    public sealed record Group(string? Name, IReadOnlyList<Link> Links);

    public static readonly IReadOnlyList<Group> Groups =
    [
        new(null, [new("/", "Heute", "today"), new("/plan", "Plan", "plan", "/days", "/week", "/morning", "/evening", "/focus", "/item"), new("/leben", "Leben", "life", "/onboarding")]),
        new("Bereiche", [
            new("/body", "Körper", "body", "/training", "/food", "/whoop"),
            new("/rest", "Ruhe", "rest"),
            new("/money", "Geld", "money"),
            new("/people", "Menschen", "people"),
            new("/calendar", "Kalender", "calendar"),
            new("/rings", "Kompass", "compass", "/compass"),
        ]),
        new("Richtung", [
            new("/lifeline/year", "Lebenslinie", "lifeline", "/lifeline"),
            new("/season", "Saison", "season"),
            new("/challenge", "Challenge", "challenge"),
            new("/projects", "Projekte", "projects", "/project"),
        ]),
        new("Mehr", [
            new("/coach", "Coach", "coach"),
            new("/bearings", "Standort", "bearings", "/stage"),
            new("/vault", "Ablage", "lock"),
            new("/log", "Logbuch", "search"),
            new("/settings", "Einstellungen", "settings", "/notifications"),
        ]),
    ];

    /// <summary>What "Mehr" lists while "Ruhig" is on: everything outside the core, nothing deleted (Peter, 26.12.2026).</summary>
    public static readonly IReadOnlyList<Group> More =
    [
        new(null, [new("/sunday", "Sonntagsstunde", "season"), new("/log", "Suche", "search"), new("/settings", "Einstellungen", "settings")]),
        new("Bereiche", [.. Groups[1].Links, new("/training", "Trainingsplan", "body"), new("/food", "Ernährung", "food"), new("/move", "Bewegen", "body"), new("/sleep", "Schlaf", "rest")]),
        new("Richtung", Groups[2].Links),
        new("Planen", [new("/plan", "Plan", "plan"), new("/days", "Woche", "plan"), new("/week", "Wochenstart", "season"), new("/morning", "Morgenfragen", "today"), new("/evening", "Abendfragen", "rest"), new("/focus", "Fokus", "today")]),
        new("Übriges", [.. Groups[3].Links.Where(l => l.Href is not ("/log" or "/settings"))]),
    ];

    /// <summary>The short sidebar of "Ruhig": the core, then "Mehr".</summary>
    public static readonly IReadOnlyList<Group> QuietGroups =
    [
        new(null, [new("/", "Heute", "today"), new("/sport", "Sport", "body"), new("/routine", "Abendroutine", "rest"), new("/sunday", "Sonntagsstunde", "season"), new("/ponyhof", "Ponyhof", "list")]),
        new(null, [new("/leben", "Mehr", "more"), new("/settings", "Einstellungen", "settings", "/notifications")]),
    ];

    public static bool IsQuiet(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<Life.Web.Settings.Quiet>()?.On == true;
    }

    /// <summary>What the page with everything else is called: "Mehr" when quiet, else "Leben".</summary>
    public static string LifeName(HttpContext context) => IsQuiet(context) ? "Mehr" : "Leben";

    /// <summary>True when the path is this link's page or one of its sub pages.</summary>
    public static bool IsCurrent(Link link, string path)
    {
        ArgumentNullException.ThrowIfNull(link);
        path = string.IsNullOrEmpty(path) ? "/" : path.TrimEnd('/');
        if (path.Length == 0)
        {
            path = "/";
        }

        if (link.Href == "/")
        {
            return path == "/";
        }

        return link.Also.Append(link.Href).Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));
    }

    private static readonly Dictionary<string, string> Paths = new(StringComparer.Ordinal)
    {
        ["today"] = "<circle cx=\"12\" cy=\"12\" r=\"8.5\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
        ["plan"] = "<rect x=\"3.5\" y=\"5\" width=\"17\" height=\"15.5\" rx=\"3.5\"/><path d=\"M3.5 10h17M8 3v4M16 3v4\"/>",
        ["life"] = "<path d=\"M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10z\"/>",
        ["body"] = "<circle cx=\"12\" cy=\"5\" r=\"2\"/><path d=\"M6 9.5h12M12 9.5v5M12 14.5 8.5 21M12 14.5l3.5 6.5\"/>",
        ["food"] = "<path d=\"M5 11h14a7 7 0 0 1-14 0zM9 20h6M9 4v3M12 3v4M15 4v3\"/>",
        ["rest"] = "<path d=\"M19 14.5A7.5 7.5 0 0 1 9.5 5a7.5 7.5 0 1 0 9.5 9.5z\"/>",
        ["money"] = "<rect x=\"3\" y=\"6\" width=\"18\" height=\"13\" rx=\"3\"/><path d=\"M3 10h18M16 14.5h1.5\"/>",
        ["people"] = "<circle cx=\"9\" cy=\"8.5\" r=\"3.2\"/><path d=\"M3.5 19c.7-3 3-4.8 5.5-4.8s4.8 1.8 5.5 4.8M16 5.5a3 3 0 0 1 0 6M17.5 14.5c1.6.6 2.6 2.2 3 4.5\"/>",
        ["calendar"] = "<rect x=\"3.5\" y=\"5\" width=\"17\" height=\"15.5\" rx=\"3.5\"/><path d=\"M3.5 10h17M8 3v4M16 3v4M8 14h2M14 14h2M8 17h2\"/>",
        ["compass"] = "<circle cx=\"12\" cy=\"12\" r=\"8.5\"/><path d=\"m15.5 8.5-2.2 4.8-4.8 2.2 2.2-4.8z\"/>",
        ["lifeline"] = "<path d=\"M3 17l5-5 4 3 8-8M15 7h5v5\"/>",
        ["season"] = "<circle cx=\"12\" cy=\"12\" r=\"8.5\"/><path d=\"M12 7v5l3.5 2\"/>",
        ["challenge"] = "<path d=\"M5 21V4M5 4h11l-2 4 2 4H5\"/>",
        ["projects"] = "<rect x=\"3.5\" y=\"4\" width=\"7\" height=\"7\" rx=\"2\"/><rect x=\"13.5\" y=\"4\" width=\"7\" height=\"7\" rx=\"2\"/><rect x=\"3.5\" y=\"14\" width=\"7\" height=\"7\" rx=\"2\"/><rect x=\"13.5\" y=\"14\" width=\"7\" height=\"7\" rx=\"2\"/>",
        ["coach"] = "<path d=\"M4 5.5h16v10H9l-5 4z\"/>",
        ["bearings"] = "<path d=\"M12 21s-6.5-6-6.5-11a6.5 6.5 0 0 1 13 0c0 5-6.5 11-6.5 11z\"/><circle cx=\"12\" cy=\"10\" r=\"2.3\"/>",
        ["lock"] = "<rect x=\"5\" y=\"10.5\" width=\"14\" height=\"10\" rx=\"2.5\"/><path d=\"M8.5 10.5V8a3.5 3.5 0 0 1 7 0v2.5\"/>",
        ["search"] = "<circle cx=\"11\" cy=\"11\" r=\"6.5\"/><path d=\"m20 20-4-4\"/>",
        ["settings"] = "<circle cx=\"12\" cy=\"12\" r=\"3\"/><path d=\"M12 3v2.5M12 18.5V21M3 12h2.5M18.5 12H21M5.6 5.6l1.8 1.8M16.6 16.6l1.8 1.8M5.6 18.4l1.8-1.8M16.6 7.4l1.8-1.8\"/>",
        ["list"] = "<path d=\"M9 6.5h11M9 12h11M9 17.5h11M4.5 6.5h.01M4.5 12h.01M4.5 17.5h.01\"/>",
        ["more"] = "<path d=\"M5.5 12h.01M12 12h.01M18.5 12h.01\"/><circle cx=\"12\" cy=\"12\" r=\"9\"/>",
        ["plus"] = "<path d=\"M12 5v14M5 12h14\"/>",
    };

    /// <summary>A line icon from the fixed set above, decorative and hidden from screen readers.</summary>
    public static IHtmlContent Icon(string name, bool small = false)
        => new HtmlString("<svg class=\"i" + (small ? " s" : "") + "\" viewBox=\"0 0 24 24\" aria-hidden=\"true\">" + Paths[name] + "</svg>");
}
