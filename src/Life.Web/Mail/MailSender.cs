using Life.Web.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Life.Web.Mail;

/// <summary>Sends a plain text mail. Without mail settings Life offers nothing that needs one.</summary>
public interface IMailSender
{
    bool Available { get; }

    Task SendAsync(string recipient, string subject, string text, CancellationToken cancellationToken);
}

/// <summary>
/// SMTP submission with STARTTLS on port 587, by default iCloud+ (smtp.mail.me.com). Certificates are checked as usual;
/// there is no way to switch that off. Host and port come from configuration, login and sender from secret files.
/// </summary>
public sealed class SmtpMailSender(SecretFiles secrets, IConfiguration configuration) : IMailSender
{
    public bool Available => secrets.Mail is not null;

    public async Task SendAsync(string recipient, string subject, string text, CancellationToken cancellationToken)
    {
        var mail = secrets.Mail ?? throw new InvalidOperationException("Mail is not set up.");
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Life", mail.From));
        message.To.Add(MailboxAddress.Parse(recipient));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = text };

        using var client = new SmtpClient { Timeout = 20_000 };
        var host = configuration["Life:MailHost"] is { Length: > 0 } configured ? configured : "smtp.mail.me.com";
        await client.ConnectAsync(host, 587, SecureSocketOptions.StartTls, cancellationToken).ConfigureAwait(false);
        await client.AuthenticateAsync(mail.User, mail.Password, cancellationToken).ConfigureAwait(false);
        await client.SendAsync(new MailKit.SendRequest(message), cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
    }
}
