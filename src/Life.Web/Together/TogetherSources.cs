using System.Globalization;
using System.Net;
using System.Text;
using Life.Web.Calendar;
using Life.Web.Configuration;
using Life.Web.Items;

namespace Life.Web.Together;

/// <summary>Where "Wir" gets its two texts from. Tests use a stand-in without network.</summary>
public interface ITogetherSources
{
    bool HasCalendar { get; }

    bool HasWeather { get; }

    /// <summary>The shared calendar as iCalendar text.</summary>
    Task<string> CalendarAsync(CancellationToken cancellationToken = default);

    /// <summary>The hourly forecast from this day on, three days, as JSON.</summary>
    Task<string> WeatherAsync(DateOnly day, CancellationToken cancellationToken = default);
}

/// <summary>
/// The shared calendar through its public iCloud link, read only and without a password, and the forecast of the German weather
/// service through Bright Sky (open data, no key). Bright Sky learns only the place, two decimals. Connections go through the
/// guarded connect step; answers are foreign input of at most 5 MB. Link and content never reach a log or a message.
/// </summary>
public sealed class WebTogetherSources(SecretFiles secrets) : ITogetherSources, IDisposable
{
    private const int MaxBytes = 5_000_000;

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

    public bool HasCalendar => secrets.SharedCalendar is not null;

    public bool HasWeather => secrets.WeatherPlace is not null;

    public Task<string> CalendarAsync(CancellationToken cancellationToken = default)
        => GetAsync(secrets.SharedCalendar ?? throw new HttpRequestException("Not set up"), CalendarRules.HostAllowed, cancellationToken);

    public Task<string> WeatherAsync(DateOnly day, CancellationToken cancellationToken = default)
    {
        var place = (secrets.WeatherPlace ?? throw new HttpRequestException("Not set up")).Split(',');
        static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return GetAsync($"https://api.brightsky.dev/weather?lat={place[0]}&lon={place[1]}&date={Iso(day)}&last_date={Iso(day.AddDays(3))}&tz=Europe/Berlin&units=dwd",
            address => address.StartsWith("https://api.brightsky.dev/", StringComparison.Ordinal), cancellationToken);
    }

    public void Dispose() => http.Dispose();

    private async Task<string> GetAsync(string address, Func<string, bool> allowed, CancellationToken cancellationToken)
    {
        for (var hop = 0; hop < 4; hop++)
        {
            if (!allowed(address))
            {
                throw new HttpRequestException("Address not allowed");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("Life/1.0");
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 307 or 308 && response.Headers.Location is { } location)
            {
                address = new Uri(new Uri(address), location).ToString();
                continue;
            }

            response.EnsureSuccessStatusCode();
            return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        }

        throw new HttpRequestException("Too many redirects");
    }
}

/// <summary>For the browser run only (Development): invented data from a folder instead of the network.</summary>
public sealed class FolderTogetherSources(string folder) : ITogetherSources
{
    public bool HasCalendar => true;

    public bool HasWeather => true;

    public Task<string> CalendarAsync(CancellationToken cancellationToken = default) => File.ReadAllTextAsync(Path.Combine(folder, "calendar.ics"), cancellationToken);

    public Task<string> WeatherAsync(DateOnly day, CancellationToken cancellationToken = default) => File.ReadAllTextAsync(Path.Combine(folder, "weather.json"), cancellationToken);
}
