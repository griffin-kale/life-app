using System.Security.Cryptography;
using Dapper;
using Life.Migrator;
using Life.Web.Auth;
using Life.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Life.Tests;

/// <summary>Stands in for Anthropic. Records what would have left the server and answers what the test sets.</summary>
public sealed class FakeClaude : Life.Web.Claude.IClaudeTransport
{
    private readonly Lock gate = new();
    private readonly List<string> prompts = [];

    public Func<string, System.Text.Json.Nodes.JsonObject> Answer { get; set; } = _ => [];

    public IReadOnlyList<string> Prompts
    {
        get
        {
            lock (gate)
            {
                return [.. prompts];
            }
        }
    }

    public Task<System.Text.Json.Nodes.JsonObject> SendAsync(string maskedPrompt, Life.Web.Claude.ClaudeModel model, int maxTokens, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            prompts.Add(maskedPrompt);
        }

        return Task.FromResult(Answer(maskedPrompt));
    }
}

/// <summary>Stands in for the web: no network in tests. Records which links were asked for and answers what the test sets.</summary>
public sealed class FakeLinks : Life.Web.Items.ILinkReader
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> asked = new();

    public Func<string, Life.Web.Items.LinkInfo?> Answer { get; set; } = _ => null;

    public IReadOnlyList<string> Asked => [.. asked];

    public Task<Life.Web.Items.LinkInfo?> ReadAsync(string url, CancellationToken cancellationToken = default)
    {
        asked.Enqueue(url);
        return Task.FromResult(Answer(url));
    }
}

/// <summary>Stands in for Open Food Facts. Records which numbers were asked for.</summary>
public sealed class FakeFoods : Life.Web.Body.IFoodLookup
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> asked = new();

    public Func<string, Life.Web.Body.Food?> Answer { get; set; } = _ => null;

    public IReadOnlyList<string> Asked => [.. asked];

    public Task<Life.Web.Body.Food?> FindAsync(string ean, CancellationToken cancellationToken = default)
    {
        asked.Enqueue(ean);
        return Task.FromResult(Answer(ean));
    }
}

/// <summary>A clock the tests can move.</summary>
/// <summary>WHOOP without network: answers come from the test, every call is counted.</summary>
public sealed class FakeWhoop : Life.Web.Whoop.IWhoopApi
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> calls = new();

    public Func<string, Life.Web.Whoop.WhoopTokens?> Exchange { get; set; } = _ => null;

    public Func<string, Life.Web.Whoop.WhoopTokens?> Refresh { get; set; } = _ => null;

    public Func<string, string, System.Text.Json.Nodes.JsonObject?> Get { get; set; } = (_, _) => new System.Text.Json.Nodes.JsonObject { ["records"] = new System.Text.Json.Nodes.JsonArray() };

    public IReadOnlyList<string> Calls => [.. calls];

    public string? LastRedirectUri { get; private set; }

    public Task<Life.Web.Whoop.WhoopTokens?> ExchangeAsync(string code, string redirectUri, CancellationToken cancellationToken = default)
    {
        calls.Enqueue("exchange");
        LastRedirectUri = redirectUri;
        return Task.FromResult(Exchange(code));
    }

    public Task<Life.Web.Whoop.WhoopTokens?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        calls.Enqueue("refresh");
        return Task.FromResult(Refresh(refreshToken));
    }

    public Task<System.Text.Json.Nodes.JsonObject?> GetAsync(string pathAndQuery, string accessToken, CancellationToken cancellationToken = default)
    {
        calls.Enqueue("get " + pathAndQuery);
        return Task.FromResult(Get(pathAndQuery, accessToken));
    }
}

/// <summary>iCloud without network: the test sets calendars and iCalendar texts, or an error.</summary>
public sealed class FakeCalDav : Life.Web.Calendar.ICalDav
{
    public IReadOnlyList<Life.Web.Calendar.RemoteCalendar> Calendars { get; set; } = [];

    public Dictionary<string, IReadOnlyList<string>> Events { get; } = new(StringComparer.Ordinal);

    public string? Failure { get; set; }

    public Task<IReadOnlyList<Life.Web.Calendar.RemoteCalendar>> CalendarsAsync(CancellationToken cancellationToken = default)
        => Failure is { } failure ? throw new Life.Web.Calendar.CalendarException(failure) : Task.FromResult(Calendars);

    public Task<IReadOnlyList<string>> EventsAsync(string href, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        => Task.FromResult(Events.GetValueOrDefault(href) ?? []);
}

public sealed class FakeTogether : Life.Web.Together.ITogetherSources
{
    public string? Calendar { get; set; }

    public string? Weather { get; set; }

    public bool Down { get; set; }

    public bool HasCalendar => Calendar is not null;

    public bool HasWeather => Weather is not null;

    public Task<string> CalendarAsync(CancellationToken cancellationToken = default) => Down ? throw new HttpRequestException("down") : Task.FromResult(Calendar!);

    public Task<string> WeatherAsync(DateOnly day, CancellationToken cancellationToken = default) => Down ? throw new HttpRequestException("down") : Task.FromResult(Weather!);
}

public sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// Starts the whole app against a real PostgreSQL database with two roles, like production:
/// an owner that runs migrations and an app role without DDL and without BYPASSRLS. All data is invented.
/// </summary>
/// <summary>Stands in for the push services: no network in tests. Records what went to which endpoint and answers what the test sets.</summary>
public sealed class FakePush : Life.Web.Push.IPushSender
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Endpoint, Life.Web.Push.PushMessage Message)> sent = new();

    public bool Available { get; set; } = true;

    public string? PublicKey => Available ? "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4" : null;

    public Func<string, Life.Web.Push.PushResult> Result { get; set; } = _ => Life.Web.Push.PushResult.Sent;

    public IReadOnlyList<(string Endpoint, Life.Web.Push.PushMessage Message)> Sent => [.. sent];

    public Task<Life.Web.Push.PushResult> SendAsync(Life.Web.Push.PushSubscription subscription, Life.Web.Push.PushMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var result = Result(subscription.Endpoint);
        if (result == Life.Web.Push.PushResult.Sent)
        {
            sent.Enqueue((subscription.Endpoint, message));
        }

        return Task.FromResult(result);
    }
}

public sealed class FakeMail : Life.Web.Mail.IMailSender
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Recipient, string Subject, string Text)> sent = new();

    public bool Available { get; set; } = true;

    public bool Fails { get; set; }

    public IReadOnlyList<(string Recipient, string Subject, string Text)> Sent => [.. sent];

    public Task SendAsync(string recipient, string subject, string text, CancellationToken cancellationToken)
    {
        if (Fails)
        {
            throw new IOException("Mail server not reachable (test).");
        }

        sent.Enqueue((recipient, subject, text));
        return Task.CompletedTask;
    }
}

public sealed class AppFixture : IAsyncLifetime
{
    // The app role is shared by all test databases of one run, so its password is drawn once per run.
    private static readonly string appPassword = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
    private static readonly SemaphoreSlim roleGate = new(1, 1);
    private readonly string suffix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
    private string secretsDirectory = "";

    public static string AdminConnection => Environment.GetEnvironmentVariable("LIFE_TEST_ADMIN_CONNECTION") ?? throw new InvalidOperationException("Missing setting: LIFE_TEST_ADMIN_CONNECTION (admin connection to a local test PostgreSQL)");

    public string OwnerConnection { get; private set; } = "";

    public string AppConnection { get; private set; } = "";

    public string EnrollmentCode { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public TestClock Clock { get; } = new();

    public FakeClaude Claude { get; } = new();

    public FakeLinks Links { get; } = new();

    public FakeFoods Foods { get; } = new();

    public FakeWhoop Whoop { get; } = new();

    public FakeCalDav CalDav { get; } = new();

    public FakeTogether Together { get; } = new();

    public FakePush Push { get; } = new();

    public FakeMail Mail { get; } = new();

    /// <summary>A superuser connection to this test database, for setting up what row security forbids the app (the setup owner).</summary>
    public string AdminDatabaseConnection => new NpgsqlConnectionStringBuilder(AdminConnection) { Database = new NpgsqlConnectionStringBuilder(OwnerConnection).Database, Pooling = false }.ConnectionString;

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public static string MigrationsDirectory => Path.Combine(RepositoryRoot, "db", "migrations");

    public static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Life.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }

    public async Task InitializeAsync()
    {
        var database = $"life_test_{suffix}";
        var ownerRole = $"life_owner_{suffix}";
        var ownerPassword = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

        await roleGate.WaitAsync();
        try
        {
            await using var admin = new NpgsqlConnection(AdminConnection);
            await admin.OpenAsync();
            // Identifiers and passwords are quoted by PostgreSQL itself (format %I / %L), never glued together here.
            await RunFormattedAsync(admin, "select format('create role %I login password %L', @A, @B)", ownerRole, ownerPassword);
            var appExists = await admin.ExecuteScalarAsync<bool>("select exists (select 1 from pg_roles where rolname = 'life_app')");
            await RunFormattedAsync(admin, appExists
                ? "select format('alter role %I login password %L', @A, @B)"
                : "select format('create role %I login password %L', @A, @B)", "life_app", appPassword);
            await RunFormattedAsync(admin, "select format('create database %I owner %I', @A, @B)", database, ownerRole);
        }
        finally
        {
            roleGate.Release();
        }

        var host = new NpgsqlConnectionStringBuilder(AdminConnection);
        OwnerConnection = new NpgsqlConnectionStringBuilder { Host = host.Host, Port = host.Port, Database = database, Username = ownerRole, Password = ownerPassword, Pooling = false }.ConnectionString;
        AppConnection = new NpgsqlConnectionStringBuilder { Host = host.Host, Port = host.Port, Database = database, Username = "life_app", Password = appPassword, Pooling = false }.ConnectionString;

        await MigrationRunner.RunAsync(OwnerConnection, MigrationsDirectory);

        secretsDirectory = Directory.CreateTempSubdirectory("life-secrets-").FullName;
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "db_app_connection"), AppConnection);
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "enrollment_code"), EnrollmentCode);
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "anthropic_api_key"), "test-only-not-a-real-key-" + suffix + suffix);
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "whoop_client_id"), "test-whoop-client-" + suffix + suffix);
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "whoop_client_secret"), "test-whoop-secret-" + suffix + suffix);
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "icloud_user"), "erfunden@beispiel.invalid");
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "icloud_app_password"), "abcd-efgh-ijkl-mnop");
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "whoop_token_key"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));

        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "cloudflare_account_id"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "cloudflare_mail_token"), "test-only-mail-token-" + suffix + suffix);
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "mail_from"), "life@beispiel.invalid");
        await File.WriteAllTextAsync(Path.Combine(secretsDirectory, "vapid_private_key"), Life.Web.Push.PushRules.NewVapidKey());

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("Life:SecretsDirectory", secretsDirectory);
            host.UseSetting("Life:Domain", "localhost");
            host.UseSetting("Life:Sorter", "off");
            host.UseSetting("Life:Whoop", "off");
            host.UseSetting("Life:Calendar", "off");
            host.UseSetting("Life:Coach", "off");
            host.UseSetting("Life:Push", "off");
            host.UseSetting("Life:Together", "off");
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.AddSingleton<Life.Web.Claude.IClaudeTransport>(Claude);
                services.AddSingleton<Life.Web.Items.ILinkReader>(Links);
                services.AddSingleton<Life.Web.Body.IFoodLookup>(Foods);
                services.AddSingleton<Life.Web.Whoop.IWhoopApi>(Whoop);
                services.AddSingleton<Life.Web.Calendar.ICalDav>(CalDav);
                services.AddSingleton<Life.Web.Together.ITogetherSources>(Together);
                services.AddSingleton<Life.Web.Push.IPushSender>(Push);
                services.AddSingleton<Life.Web.Mail.IMailSender>(Mail);
            });
        });
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        Directory.Delete(secretsDirectory, recursive: true);

        // Every run leaves its own database and owner role behind otherwise.
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(AdminConnection);
        await admin.OpenAsync();
        await RunFormattedAsync(admin, "select format('drop database if exists %I with (force)', @A, @B)", $"life_test_{suffix}", "");
        await RunFormattedAsync(admin, "select format('drop role if exists %I', @A, @B)", $"life_owner_{suffix}", "");
    }

    public HttpClient CreateClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    /// <summary>An invented person with a fresh session. Returns the id and a signed-in client.</summary>
    public async Task<(Guid UserId, HttpClient Client)> SignedInAsync(string name = "Testmensch")
    {
        var userId = Guid.NewGuid();
        var database = Factory.Services.GetRequiredService<Database>();
        await database.AsUserAsync(userId, (connection, transaction) =>
            connection.ExecuteAsync("insert into users (id, display_name) values (@Id, @Name)", new { Id = userId, Name = name }, transaction));
        var token = await Factory.Services.GetRequiredService<SessionStore>().StartAsync(userId);
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionStore.CookieName}={token}");
        return (userId, client);
    }

    private static async Task RunFormattedAsync(NpgsqlConnection admin, string formatQuery, string a, string b)
    {
        var statement = await admin.ExecuteScalarAsync<string>(formatQuery, new { A = a, B = b });
        await admin.ExecuteAsync(statement!);
    }
}

[CollectionDefinition("passkeys")]
public sealed class PasskeyGroup : ICollectionFixture<AppFixture>;

[CollectionDefinition("app")]
public sealed class AppGroup : ICollectionFixture<AppFixture>;
