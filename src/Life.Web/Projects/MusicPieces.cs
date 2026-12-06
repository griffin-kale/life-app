namespace Life.Web.Projects;

/// <summary>
/// Ten Musopen recordings, CC0, served from Life itself (sources in docs/MUSIK-QUELLEN.md).
/// Fokus-Welle is the same music with a fast, quiet volume wave (16 Hz), after the study behind Brain.fm. Noise is made in the browser.
/// </summary>
public static class MusicPieces
{
    public static readonly IReadOnlyList<(string File, string Title)> All =
    [
        ("m01", "Bach · Goldberg-Variationen, Aria"),
        ("m02", "Chopin · Nocturne op. 15 Nr. 1"),
        ("m07", "Albinoni · Oboenkonzert op. 9 Nr. 2, Adagio"),
        ("m03", "Chopin · Nocturne op. 15 Nr. 2"),
        ("m08", "Beethoven · Pathétique, Adagio cantabile"),
        ("m04", "Chopin · Nocturne op. 55 Nr. 1"),
        ("m09", "Brahms · 3. Sinfonie, Poco allegretto"),
        ("m05", "Chopin · Nocturne op. 55 Nr. 2"),
        ("m10", "Brahms · 2. Sinfonie, Adagio non troppo"),
        ("m06", "Chopin · Nocturne op. posth. 72 Nr. 1"),
    ];
}
