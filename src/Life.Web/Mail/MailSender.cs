using System.Net.Http.Json;
using System.Text.Json;
using Life.Web.Configuration;

namespace Life.Web.Mail;

/// <summary>Sends a plain text mail. Without mail settings Life offers nothing that needs one.</summary>
public interface IMailSender
{
    bool Available { get; }

    Task SendAsync(string recipient, string subject, string text, CancellationToken cancellationToken);
}

/// <summary>
/// Sends through Cloudflare Email Sending over its REST API (Peter, 7.12.2026). The token may only send mail; it opens no mailbox.
/// HTTPS to api.cloudflare.com only, so no mail port has to be open on the server. Account, token and sender come from secret files.
/// </summary>
public sealed class CloudflareMailSender(HttpClient http, SecretFiles secrets) : IMailSender
{
    public bool Available => secrets.Mail is not null;

    public async Task SendAsync(string recipient, string subject, string text, CancellationToken cancellationToken)
    {
        var mail = secrets.Mail ?? throw new InvalidOperationException("Mail is not set up.");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"https://api.cloudflare.com/client/v4/accounts/{mail.AccountId}/email/sending/send"))
        {
            Content = JsonContent.Create(new { from = mail.From, to = recipient, subject, text }),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mail.Token);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            // Only the status and Cloudflare's error numbers, never the address or the text.
            var codes = "";
            try
            {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (body.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                {
                    codes = string.Join(",", errors.EnumerateArray().Select(e => e.TryGetProperty("code", out var c) ? c.ToString() : "?"));
                }
            }
            catch (JsonException)
            {
            }

            throw new HttpRequestException($"Cloudflare answered {(int)response.StatusCode} {codes}".TrimEnd());
        }
    }
}
