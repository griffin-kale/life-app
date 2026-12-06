using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Life.Web.Configuration;
using Life.Web.Items;

namespace Life.Web.Calendar;

public sealed record RemoteCalendar(string Href, string Name, string Color);

public sealed class CalendarException(string message) : Exception(message);

/// <summary>Reads the iCloud calendar. Tests use a stand-in without network.</summary>
public interface ICalDav
{
    Task<IReadOnlyList<RemoteCalendar>> CalendarsAsync(CancellationToken cancellationToken = default);

    /// <summary>The raw iCalendar texts of the events in the window.</summary>
    Task<IReadOnlyList<string>> EventsAsync(string href, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default);
}

/// <summary>
/// Read-only CalDAV against iCloud. Every address, also from redirects and answers, must be an iCloud host;
/// connections go through the guarded connect step. Answers are foreign input: at most 5 MB, XML without DTD, nothing into the log.
/// </summary>
public sealed class ICloudCalDav(SecretFiles secrets) : ICalDav, IDisposable
{
    private const string Start = "https://caldav.icloud.com/";
    private const int MaxBytes = 5_000_000;
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace CalDavNs = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";

    private readonly HttpClient http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = (context, token) => WebLinkReader.ConnectPublicAsync(context.DnsEndPoint, token),
    })
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = MaxBytes,
    };

    public async Task<IReadOnlyList<RemoteCalendar>> CalendarsAsync(CancellationToken cancellationToken = default)
    {
        var (principalXml, principalUrl) = await SendAsync("PROPFIND", Start, "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:current-user-principal/></d:prop></d:propfind>", "0", cancellationToken).ConfigureAwait(false);
        var principal = principalXml.Descendants(Dav + "current-user-principal").Elements(Dav + "href").FirstOrDefault()?.Value.Trim()
            ?? throw new CalendarException("Kalender: kein Konto gefunden.");
        var (homeXml, homeUrl) = await SendAsync("PROPFIND", Resolve(principalUrl, principal), "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><c:calendar-home-set/></d:prop></d:propfind>", "0", cancellationToken).ConfigureAwait(false);
        var home = homeXml.Descendants(CalDavNs + "calendar-home-set").Elements(Dav + "href").FirstOrDefault()?.Value.Trim()
            ?? throw new CalendarException("Kalender: keine Kalender gefunden.");
        var (listXml, listUrl) = await SendAsync("PROPFIND", Resolve(homeUrl, home), "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:ic=\"http://apple.com/ns/ical/\"><d:prop><d:displayname/><d:resourcetype/><ic:calendar-color/><c:supported-calendar-component-set/></d:prop></d:propfind>", "1", cancellationToken).ConfigureAwait(false);
        return [.. listXml.Descendants(Dav + "response")
            .Where(r => r.Descendants(Dav + "resourcetype").Elements(CalDavNs + "calendar").Any())
            .Where(r => !r.Descendants(CalDavNs + "supported-calendar-component-set").Any() || r.Descendants(CalDavNs + "comp").Any(c => (string?)c.Attribute("name") == "VEVENT"))
            .Select(r => new RemoteCalendar(
                Resolve(listUrl, r.Element(Dav + "href")?.Value.Trim() ?? ""),
                Clip(r.Descendants(Dav + "displayname").FirstOrDefault()?.Value, 80, "Kalender"),
                Clip(r.Descendants(Apple + "calendar-color").FirstOrDefault()?.Value, 9, "")))
            .Where(c => CalendarRules.HostAllowed(c.Href))];
    }

    public async Task<IReadOnlyList<string>> EventsAsync(string href, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var body = $"<?xml version=\"1.0\"?><c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><c:calendar-data/></d:prop><c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\"><c:time-range start=\"{Utc(windowStart)}\" end=\"{Utc(windowEnd)}\"/></c:comp-filter></c:comp-filter></c:filter></c:calendar-query>";
        var (xml, _) = await SendAsync("REPORT", href, body, "1", cancellationToken).ConfigureAwait(false);
        return [.. xml.Descendants(CalDavNs + "calendar-data").Select(d => d.Value).Where(v => v.Contains("BEGIN:VCALENDAR", StringComparison.Ordinal)).Take(2000)];
    }

    public void Dispose() => http.Dispose();

    private static string Resolve(string baseUrl, string href) => Uri.TryCreate(new Uri(baseUrl), href, out var uri) ? uri.ToString() : "";

    private static string Clip(string? value, int max, string fallback)
    {
        var clean = (value ?? "").Trim();
        return clean.Length == 0 ? fallback : clean.Length > max ? clean[..max] : clean;
    }

    private async Task<(XDocument Xml, string Url)> SendAsync(string method, string url, string body, string depth, CancellationToken cancellationToken)
    {
        if (secrets.ICloud is not { } icloud)
        {
            throw new CalendarException("Kalender: noch nicht eingerichtet.");
        }

        var target = url;
        for (var hop = 0; hop < 4; hop++)
        {
            if (!CalendarRules.HostAllowed(target))
            {
                throw new CalendarException("Kalender: unerwartete Adresse.");
            }

            using var request = new HttpRequestMessage(new HttpMethod(method), target) { Content = new StringContent(body, Encoding.UTF8, "application/xml") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{icloud.User}:{icloud.Password}")));
            request.Headers.Add("Depth", depth);
            request.Headers.UserAgent.ParseAdd("Life/1.0");
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
            {
                throw new CalendarException("Kalender: iCloud antwortet nicht.");
            }

            using (response)
            {
                if ((int)response.StatusCode is 301 or 302 or 307 or 308)
                {
                    target = response.Headers.Location is { } location ? new Uri(new Uri(target), location).ToString() : "";
                    continue;
                }

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    throw new CalendarException("Kalender: iCloud lehnt die Anmeldung ab. App-spezifisches Passwort prüfen.");
                }

                if ((int)response.StatusCode is not (207 or 200))
                {
                    throw new CalendarException($"Kalender: iCloud meldet {(int)response.StatusCode}.");
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                return (ReadXml(bytes), target);
            }
        }

        throw new CalendarException("Kalender: zu viele Weiterleitungen.");
    }

    /// <summary>XML from outside: no DTD, no external entities, a size cap.</summary>
    public static XDocument ReadXml(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            using var stream = new MemoryStream(bytes);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes * 2L });
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw new CalendarException("Kalender: iCloud schickt kein lesbares XML.");
        }
    }
}
