using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Life.Web.Items;

/// <summary>Reads what a link is about. The web reader is the only one in the app; tests use a stand-in without network.</summary>
public interface ILinkReader
{
    Task<LinkInfo?> ReadAsync(string url, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads a public web page from the server. The check of the address happens when the connection is made, with our own DNS lookup,
/// so a DNS answer that changes between check and request gains nothing. Redirects are followed one by one, each target checked again.
/// No cookies, no credentials, at most 1.5 MB in 8 seconds, only HTML is read. Errors mean "nothing learned", never a crash.
/// </summary>
public sealed class WebLinkReader : ILinkReader, IDisposable
{
    private readonly ILogger<WebLinkReader> logger;
    private readonly HttpClient http;

    public WebLinkReader(ILogger<WebLinkReader> logger)
        : this(logger, ConnectPublicAsync)
    {
    }

    /// <summary>For tests: the connect step can be replaced to count or refuse connections. The app always uses the guarded one.</summary>
    public WebLinkReader(ILogger<WebLinkReader> logger, Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect)
    {
        this.logger = logger;
        http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = connect,
        })
        {
            Timeout = LinkRules.Timeout,
            MaxResponseContentBufferSize = LinkRules.MaxBytes,
        };
    }

    public async Task<LinkInfo?> ReadAsync(string url, CancellationToken cancellationToken = default)
    {
        try
        {
            if (LinkRules.VideoId(url) is { } id)
            {
                // Only the video id goes to YouTube, at its fixed oEmbed address.
                var answer = await GetAsync(new Uri("https://www.youtube.com/oembed?format=json&url=" + Uri.EscapeDataString("https://www.youtube.com/watch?v=" + id)), "json", cancellationToken).ConfigureAwait(false);
                var video = answer is null ? null : JsonNode.Parse(answer.Value.Body) as JsonObject;
                var title = video?["title"] is JsonValue t && t.TryGetValue<string>(out var text) ? text : "";
                var author = video?["author_name"] is JsonValue a && a.TryGetValue<string>(out var name) ? name : "";
                return new LinkInfo(Short(title, 200), Short(author.Length > 0 ? "YouTube · " + author : "YouTube", 120), "", true);
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || await GetAsync(address, "html", cancellationToken).ConfigureAwait(false) is not { } page)
            {
                return null;
            }

            var (pageTitle, excerpt) = LinkRules.ReadHtml(page.Body);
            var host = page.Address.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? page.Address.IdnHost[4..] : page.Address.IdnHost;
            return new LinkInfo(Short(pageTitle, 200), Short(host, 120), excerpt, false);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException or System.Text.Json.JsonException && !cancellationToken.IsCancellationRequested)
        {
            // The address may hold private words, so it never goes into the log. Only the kind of failure does.
            NotReadable(logger, error.GetType().Name, null);
            return null;
        }
    }

    /// <summary>Reads a JSON answer from a fixed public address, with every guard of the page reader. Null when nothing usable came back.</summary>
    public async Task<string?> ReadJsonAsync(Uri address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        try
        {
            return (await GetAsync(address, "json", cancellationToken).ConfigureAwait(false))?.Body;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
        {
            NotReadable(logger, error.GetType().Name, null);
            return null;
        }
    }

    public void Dispose() => http.Dispose();

    private static readonly Action<ILogger, string, Exception?> NotReadable =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(3, "LinkNotReadable"), "Link not readable: {Kind}");

    private async Task<(Uri Address, string Body)?> GetAsync(Uri start, string kind, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(LinkRules.Timeout);
        var address = start;
        for (var hop = 0; hop <= LinkRules.MaxRedirects; hop++)
        {
            if (LinkRules.AddressError(address) is not null)
            {
                return null;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Life)");
            request.Headers.AcceptLanguage.ParseAdd("de,en");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (response.Headers.Location is not { } next)
                {
                    return null;
                }

                address = next.IsAbsoluteUri ? next : new Uri(address, next);
                continue;
            }

            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!response.IsSuccessStatusCode || !type.Contains(kind, StringComparison.OrdinalIgnoreCase) || response.Content.Headers.ContentLength > LinkRules.MaxBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var buffer = new byte[LinkRules.MaxBytes];
            var read = 0;
            while (read < buffer.Length && await stream.ReadAsync(buffer.AsMemory(read), deadline.Token).ConfigureAwait(false) is var got and > 0)
            {
                read += got;
            }

            return (address, Encoding.UTF8.GetString(buffer, 0, read));
        }

        return null;
    }

    private static ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        => ConnectPublicAsync(context.DnsEndPoint, cancellationToken);

    /// <summary>Resolves the host itself and connects only when every address is public. One internal address and nothing happens.</summary>
    public static async ValueTask<Stream> ConnectPublicAsync(DnsEndPoint endpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var addresses = IPAddress.TryParse(endpoint.Host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);
        var target = LinkRules.PickAddress(addresses) ?? throw new HttpRequestException("Interne Adresse nicht erlaubt");
        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(target, endpoint.Port), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static string Short(string text, int max) => Life.Web.Projects.ProjectRules.Clean(text, max);
}
