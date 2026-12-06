using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Life.Web.Configuration;
using Life.Web.Items;

namespace Life.Web.Whoop;

/// <summary>Talks to WHOOP. Tests use a stand-in without network.</summary>
public interface IWhoopApi
{
    Task<WhoopTokens?> ExchangeAsync(string code, string redirectUri, CancellationToken cancellationToken = default);

    Task<WhoopTokens?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default);

    /// <summary>A GET below /developer with the person's access token. Null on any failure.</summary>
    Task<JsonObject?> GetAsync(string pathAndQuery, string accessToken, CancellationToken cancellationToken = default);
}

/// <summary>
/// Only https://api.prod.whoop.com, through the guarded connect step of the link reader: no redirects, no cookies,
/// at most 2 MB in 15 seconds. Tokens and answers never go into the log.
/// </summary>
public sealed class WhoopHttpApi(SecretFiles secrets) : IWhoopApi, IDisposable
{
    private const int MaxBytes = 2_000_000;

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
        BaseAddress = new Uri("https://" + WhoopRules.Host),
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = MaxBytes,
    };

    public Task<WhoopTokens?> ExchangeAsync(string code, string redirectUri, CancellationToken cancellationToken = default)
        => TokenAsync([new("grant_type", "authorization_code"), new("code", code), new("redirect_uri", redirectUri)], cancellationToken);

    public Task<WhoopTokens?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
        => TokenAsync([new("grant_type", "refresh_token"), new("refresh_token", refreshToken), new("scope", "offline")], cancellationToken);

    public async Task<JsonObject?> GetAsync(string pathAndQuery, string accessToken, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/developer" + pathAndQuery);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        return await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => http.Dispose();

    private async Task<WhoopTokens?> TokenAsync(List<KeyValuePair<string, string>> fields, CancellationToken cancellationToken)
    {
        if (secrets.Whoop is not { } whoop)
        {
            return null;
        }

        fields.Add(new("client_id", whoop.ClientId));
        fields.Add(new("client_secret", whoop.ClientSecret));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/oauth2/token") { Content = new FormUrlEncodedContent(fields) };
        return WhoopRules.Tokens(await SendAsync(request, cancellationToken).ConfigureAwait(false));
    }

    private async Task<JsonObject?> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
