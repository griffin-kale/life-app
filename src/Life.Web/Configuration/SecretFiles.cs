namespace Life.Web.Configuration;

/// <summary>
/// Secrets come from files (Docker secrets), never from .env or environment variables.
/// The app refuses to start when one is missing, short or a placeholder. Messages name the setting, never the value.
/// </summary>
public sealed class SecretFiles
{
    private const int MinimumLength = 32;
    private static readonly string[] Placeholders = ["changeme", "change-me", "placeholder", "example", "todo", "xxxx"];

    private SecretFiles(string appConnectionString, string enrollmentCode, string anthropicApiKey, WhoopSecrets? whoop, ICloudSecrets? icloud = null, string? vapidPrivateKey = null, MailSecrets? mail = null, string? sharedCalendar = null, string? weatherPlace = null)
    {
        SharedCalendar = sharedCalendar;
        WeatherPlace = weatherPlace;
        Mail = mail;
        VapidPrivateKey = vapidPrivateKey;
        ICloud = icloud;
        AppConnectionString = appConnectionString;
        EnrollmentCode = enrollmentCode;
        AnthropicApiKey = anthropicApiKey;
        Whoop = whoop;
    }

    /// <summary>
    /// WHOOP is optional: without its three files Life starts and hides WHOOP. With only some of them it refuses to start,
    /// because a half-done setup is a mistake, never a choice. Client id and secret come from WHOOP; the token key is generated on the server.
    /// </summary>
    public WhoopSecrets? Whoop { get; }

    /// <summary>
    /// The iCloud calendar is optional too: without both files Life hides the calendar. Apple ID and an app-specific password
    /// (appleid.apple.com, four groups of four letters), entered by hand on the server. Life only reads the calendar.
    /// </summary>
    public ICloudSecrets? ICloud { get; }

    /// <summary>
    /// Notifications are optional: without the file Life hides them. The private P-256 scalar for VAPID, base64url,
    /// made on the server with `Life.Migrator --new-push-key &lt;secrets directory&gt;`.
    /// </summary>
    public string? VapidPrivateKey { get; }

    /// <summary>
    /// Mail is optional: without its three files Life offers no sign-in by mail. Cloudflare account id, an API token that may only
    /// send mail, and the sender address, entered by hand on the server.
    /// </summary>
    public MailSecrets? Mail { get; }

    /// <summary>
    /// The public link of the shared iCloud calendar, optional. Whoever knows it can read the calendar, so it is a secret.
    /// "webcal" becomes https.
    /// </summary>
    public string? SharedCalendar { get; }

    /// <summary>The place the forecast is for, "latitude,longitude" with two decimals at most, optional. Not secret, but nobody's business.</summary>
    public string? WeatherPlace { get; }

    /// <summary>The one value from a foreign service. Entered by hand on the server, hidden.</summary>
    public string AnthropicApiKey { get; }

    public string AppConnectionString { get; }

    /// <summary>Generated on the server. Lets the first person enrol once, then never again.</summary>
    public string EnrollmentCode { get; }

    public static SecretFiles Load(string directory)
    {
        string[] whoop = ["whoop_client_id", "whoop_client_secret", "whoop_token_key"];
        var present = whoop.Count(name => File.Exists(Path.Combine(directory, name)));
        if (present is > 0 and < 3)
        {
            throw new InvalidOperationException("Incomplete setting: " + string.Join(", ", whoop.Where(name => !File.Exists(Path.Combine(directory, name)))));
        }

        string[] icloud = ["icloud_user", "icloud_app_password"];
        var icloudPresent = icloud.Count(name => File.Exists(Path.Combine(directory, name)));
        if (icloudPresent == 1)
        {
            throw new InvalidOperationException("Incomplete setting: " + string.Join(", ", icloud.Where(name => !File.Exists(Path.Combine(directory, name)))));
        }

        string[] mail = ["cloudflare_account_id", "cloudflare_mail_token", "mail_from"];
        var mailPresent = mail.Count(name => File.Exists(Path.Combine(directory, name)));
        if (mailPresent is > 0 and < 3)
        {
            throw new InvalidOperationException("Incomplete setting: " + string.Join(", ", mail.Where(name => !File.Exists(Path.Combine(directory, name)))));
        }

        static bool IsAddress(string v) => v.Length is >= 5 and <= 200 && v.Contains('@', StringComparison.Ordinal) && !v.Any(char.IsWhiteSpace);

        return new(Read(directory, "db_app_connection"), Read(directory, "enrollment_code"), Read(directory, "anthropic_api_key"),
            present == 3 ? new WhoopSecrets(Read(directory, whoop[0]), Read(directory, whoop[1]), Read(directory, whoop[2])) : null,
            icloudPresent == 2
                ? new ICloudSecrets(
                    ReadShaped(directory, icloud[0], v => v.Length is >= 5 and <= 200 && v.Contains('@', StringComparison.Ordinal) && !v.Any(char.IsWhiteSpace)),
                    ReadShaped(directory, icloud[1], v => System.Text.RegularExpressions.Regex.IsMatch(v, "^[a-z]{4}-[a-z]{4}-[a-z]{4}-[a-z]{4}$")))
                : null,
            File.Exists(Path.Combine(directory, "vapid_private_key"))
                ? ReadShaped(directory, "vapid_private_key", v => System.Text.RegularExpressions.Regex.IsMatch(v, "^[A-Za-z0-9_-]{43}$"))
                : null,
            mailPresent == 3
                ? new MailSecrets(
                    ReadShaped(directory, mail[0], v => System.Text.RegularExpressions.Regex.IsMatch(v, "^[0-9a-f]{32}$")),
                    Read(directory, mail[1]),
                    ReadShaped(directory, mail[2], IsAddress))
                : null,
            File.Exists(Path.Combine(directory, "shared_calendar"))
                ? Https(ReadShaped(directory, "shared_calendar", v => v.Length <= 500 && Calendar.CalendarRules.HostAllowed(Https(v))))
                : null,
            File.Exists(Path.Combine(directory, "weather_place"))
                ? ReadShaped(directory, "weather_place", v => System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{1,2}(\.\d{1,2})?,\d{1,3}(\.\d{1,2})?$"))
                : null);
    }

    private static string Https(string link) => link.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) ? "https://" + link[9..] : link;

    /// <summary>For values with a fixed shape that are shorter than generated secrets.</summary>
    private static string ReadShaped(string directory, string name, Func<string, bool> shape)
    {
        var value = File.ReadAllText(Path.Combine(directory, name)).Trim();
        if (!shape(value) || Placeholders.Any(p => value.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Setting has the wrong form: {name}");
        }

        return value;
    }

    private static string Read(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Missing setting: {name}");
        }

        var value = File.ReadAllText(path).Trim();
        if (value.Length < MinimumLength)
        {
            throw new InvalidOperationException($"Setting too short: {name}");
        }

        if (Placeholders.Any(p => value.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Setting is a placeholder: {name}");
        }

        return value;
    }
}

/// <summary>The three WHOOP settings. They never appear in a message, a log or a page.</summary>
public sealed record WhoopSecrets(string ClientId, string ClientSecret, string TokenKey)
{
    public override string ToString() => "WhoopSecrets";
}

/// <summary>Apple ID and app-specific password for reading the iCloud calendar. Never in a message, a log or a page.</summary>
public sealed record ICloudSecrets(string User, string Password)
{
    public override string ToString() => "ICloudSecrets";
}

/// <summary>Cloudflare account, send-only token and sender address for sign-in codes. Never in a message, a log or a page.</summary>
public sealed record MailSecrets(string AccountId, string Token, string From)
{
    public override string ToString() => "MailSecrets";
}
