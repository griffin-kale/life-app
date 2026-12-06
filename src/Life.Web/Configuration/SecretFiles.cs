namespace Life.Web.Configuration;

/// <summary>
/// Secrets come from files (Docker secrets), never from .env or environment variables.
/// The app refuses to start when one is missing, short or a placeholder. Messages name the setting, never the value.
/// </summary>
public sealed class SecretFiles
{
    private const int MinimumLength = 32;
    private static readonly string[] Placeholders = ["changeme", "change-me", "placeholder", "example", "todo", "xxxx"];

    private SecretFiles(string appConnectionString, string enrollmentCode, string anthropicApiKey)
    {
        AppConnectionString = appConnectionString;
        EnrollmentCode = enrollmentCode;
        AnthropicApiKey = anthropicApiKey;
    }

    /// <summary>The one value from a foreign service. Entered by hand on the server, hidden.</summary>
    public string AnthropicApiKey { get; }

    public string AppConnectionString { get; }

    /// <summary>Generated on the server. Lets the first person enrol once, then never again.</summary>
    public string EnrollmentCode { get; }

    public static SecretFiles Load(string directory) => new(Read(directory, "db_app_connection"), Read(directory, "enrollment_code"), Read(directory, "anthropic_api_key"));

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
