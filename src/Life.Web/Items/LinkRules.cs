using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Life.Web.Items;

/// <summary>What Life learned about a link: a title, where it is from, and a short excerpt of the page text.</summary>
public sealed record LinkInfo(string Title, string Source, string Excerpt, bool Video);

/// <summary>
/// Rules for reading a link from the server without reaching inside: only https on port 443, no credentials in the address,
/// never a private, local or special address, whatever DNS says and wherever a redirect points. Pure, without network.
/// </summary>
public static partial class LinkRules
{
    public const int MaxRedirects = 3;
    public const int MaxBytes = 1_500_000;
    public const int MaxExcerpt = 6000;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"<(script|style|noscript|svg|template)\b[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"<title[^>]*>([^<]*)", RegexOptions.IgnoreCase)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdPattern();

    /// <summary>The first web address in a text, without a trailing full stop or bracket.</summary>
    public static string? FirstUrl(string? text)
    {
        var match = UrlPattern().Match(text ?? "");
        return match.Success ? match.Value.TrimEnd('.', ',', ';', ':', ')', ']', '!', '?') : null;
    }

    /// <summary>Null when the address may be read, otherwise why not.</summary>
    public static string? AddressError(Uri? address)
    {
        if (address is null || !address.IsAbsoluteUri)
        {
            return "keine Adresse";
        }

        if (address.Scheme != Uri.UriSchemeHttps)
        {
            return "nur https";
        }

        if (address.Port != 443)
        {
            return "nur der Standard-Port";
        }

        if (address.UserInfo.Length > 0)
        {
            return "keine Zugangsdaten in der Adresse";
        }

        if (IPAddress.TryParse(address.IdnHost.Trim('[', ']'), out var literal) && !IsPublic(literal))
        {
            return "interne Adresse";
        }

        return address.IdnHost.Contains('.', StringComparison.Ordinal) && !address.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            && !address.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) && !address.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            ? null : "interne Adresse";
    }

    /// <summary>
    /// False for every address a server must never reach on behalf of a page: loopback, private networks, link local (cloud metadata),
    /// carrier NAT, multicast, documentation and benchmark ranges, IPv6 unique local, and IPv4 hidden in IPv6.
    /// </summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublic(address.MapToIPv4());
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var (a, b, c) = (bytes[0], bytes[1], bytes[2]);
            return !(a == 0 || a == 10 || a == 127 || a >= 224
                || (a == 100 && b is >= 64 and <= 127)
                || (a == 169 && b == 254)
                || (a == 172 && b is >= 16 and <= 31)
                || (a == 192 && b == 168)
                || (a == 192 && b == 0 && c is 0 or 2)
                || (a == 198 && b is 18 or 19)
                || (a == 198 && b == 51 && c == 100)
                || (a == 203 && b == 0 && c == 113));
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6None) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6Teredo)
        {
            return false;
        }

        // fc00::/7 unique local, 64:ff9b::/96 NAT64, 2001:db8::/32 documentation, 2002::/16 6to4 (can wrap an IPv4 address).
        return !((bytes[0] & 0xfe) == 0xfc
            || (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b)
            || (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8)
            || (bytes[0] == 0x20 && bytes[1] == 0x02));
    }

    /// <summary>Only when every address DNS gives is public; then the first one. One internal address spoils the whole answer.</summary>
    public static IPAddress? PickAddress(IReadOnlyList<IPAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return addresses.Count > 0 && addresses.All(IsPublic) ? addresses[0] : null;
    }

    /// <summary>The eleven characters of a YouTube video, nothing else of the address: no time marks, playlists or tracking.</summary>
    public static string? VideoId(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address))
        {
            return null;
        }

        var host = address.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? address.Host[4..] : address.Host.StartsWith("m.", StringComparison.OrdinalIgnoreCase) ? address.Host[2..] : address.Host;
        var id = host.ToLowerInvariant() switch
        {
            "youtu.be" => address.AbsolutePath.Trim('/').Split('/')[0],
            "youtube.com" => QueryValue(address.Query, "v") ?? (address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is [var kind, var value, ..] && kind is "shorts" or "embed" or "live" ? value : null),
            _ => null,
        };
        return id is not null && VideoIdPattern().IsMatch(id) ? id : null;
    }

    /// <summary>Title and text of a page. Scripts, styles and markup are gone; entities are decoded; the excerpt is cut.</summary>
    public static (string Title, string Text) ReadHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var title = Meta(html, "og:title") ?? (TitleTag().Match(html) is { Success: true } found ? found.Groups[1].Value : "");
        var description = Meta(html, "og:description") ?? Meta(html, "description") ?? "";
        var body = Space().Replace(WebUtility.HtmlDecode(Tag().Replace(Hidden().Replace(html, " "), " ")), " ").Trim();
        var text = Space().Replace(WebUtility.HtmlDecode(description) + " " + body, " ").Trim();
        return (Space().Replace(WebUtility.HtmlDecode(title), " ").Trim(), text.Length > MaxExcerpt ? text[..MaxExcerpt] : text);
    }

    private static string? Meta(string html, string name)
    {
        var match = Regex.Match(html, "<meta[^>]+(?:property|name)=[\"']" + Regex.Escape(name) + "[\"'][^>]*content=[\"']([^\"']*)", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? QueryValue(string query, string key)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == key)
            {
                return Uri.UnescapeDataString(parts[1]);
            }
        }

        return null;
    }
}
