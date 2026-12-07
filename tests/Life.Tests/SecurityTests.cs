using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Life.Migrator;
using Life.Web.Auth;
using Life.Web.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Life.Tests;

[Collection("app")]
public sealed class SecurityTests(AppFixture app)
{
    [Fact]
    public async Task Pages_carry_a_nonce_csp_without_unsafe_inline_and_the_other_headers()
    {
        var (_, client) = await app.SignedInAsync();
        var first = await client.GetAsync("/");
        var second = await client.GetAsync("/");
        var csp = first.Headers.GetValues("Content-Security-Policy").Single();

        Assert.StartsWith("default-src 'none'", csp, StringComparison.Ordinal);
        Assert.Matches("script-src 'nonce-[A-Za-z0-9_-]{24}'", csp);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("http", csp, StringComparison.Ordinal);
        Assert.NotEqual(csp, second.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", first.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", first.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", first.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("max-age=63072000", first.Headers.GetValues("Strict-Transport-Security").Single(), StringComparison.Ordinal);
        Assert.Equal("no-store", first.Headers.GetValues("Cache-Control").Single());
        Assert.False(first.Headers.Contains("Server"));
    }

    [Fact]
    public void A_local_origin_with_a_port_exists_only_for_localhost_in_development()
    {
        Assert.Equal("https://life.example", Life.Web.Auth.SiteAddress.Create("life.example", isDevelopment: false, developmentOrigin: null).Origin);
        Assert.Equal("https://localhost:5443", Life.Web.Auth.SiteAddress.Create("localhost", isDevelopment: true, "https://localhost:5443").Origin);
        Assert.Throws<InvalidOperationException>(() => Life.Web.Auth.SiteAddress.Create("localhost", isDevelopment: false, "http://localhost:5080"));
        Assert.Throws<InvalidOperationException>(() => Life.Web.Auth.SiteAddress.Create("life.example", isDevelopment: true, "http://localhost:5080"));
        Assert.Throws<InvalidOperationException>(() => Life.Web.Auth.SiteAddress.Create("localhost", isDevelopment: true, "http://evil.example"));
        Assert.Throws<InvalidOperationException>(() => Life.Web.Auth.SiteAddress.Create("localhost", isDevelopment: true, "http://localhost.evil.example"));
    }

    [Fact]
    public async Task A_forwarded_https_header_from_an_unknown_sender_is_not_believed()
    {
        // No proxy network is configured here, so nobody may claim the request came in over HTTPS.
        var client = app.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost"), AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        request.Headers.Add("X-Forwarded-Proto", "https");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.DoesNotContain("antiforgery", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Everything_that_is_not_a_page_gets_default_src_none()
    {
        var client = app.CreateClient();
        foreach (var path in new[] { "/css/life.css", "/health" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("default-src 'none'; frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        }
    }

    [Fact]
    public async Task Pages_load_nothing_from_other_servers_and_have_no_inline_script_or_style()
    {
        var (_, client) = await app.SignedInAsync();
        foreach (var path in new[] { "/", "/capture" })
        {
            var html = await client.GetStringAsync(path);
            Assert.DoesNotMatch("(src|href)=\"(https?:)?//", html);
            Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(" style=", html, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task A_session_ends_after_two_hours_idle_and_after_twelve_hours_in_total()
    {
        var sessions = app.Factory.Services.GetRequiredService<SessionStore>();
        var start = app.Clock.Now;
        try
        {
            var (userId, _) = await app.SignedInAsync();
            var idle = await sessions.StartAsync(userId);
            app.Clock.Now = start.AddMinutes(119);
            Assert.Equal(userId, await sessions.ValidateAsync(idle));
            app.Clock.Now = start.AddMinutes(119 + 121);
            Assert.Null(await sessions.ValidateAsync(idle));

            app.Clock.Now = start;
            var total = await sessions.StartAsync(userId);
            for (var hour = 1; hour <= 11; hour++)
            {
                app.Clock.Now = start.AddHours(hour);
                Assert.Equal(userId, await sessions.ValidateAsync(total));
            }

            app.Clock.Now = start.AddHours(12).AddMinutes(1);
            Assert.Null(await sessions.ValidateAsync(total));
            app.Clock.Now = start;
            Assert.Null(await sessions.ValidateAsync(total));
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task The_database_stores_only_the_hash_of_a_session_token()
    {
        var (userId, _) = await app.SignedInAsync();
        var token = await app.Factory.Services.GetRequiredService<SessionStore>().StartAsync(userId);
        await using var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(AppFixture.AdminConnection) { Database = new NpgsqlConnectionStringBuilder(app.OwnerConnection).Database }.ConnectionString);
        var dump = await admin.QueryAsync<string>("select encode(token_hash, 'escape') || id::text from sessions");
        Assert.DoesNotContain(dump, row => row.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_context_the_app_role_sees_nothing_and_cannot_write()
    {
        await app.SignedInAsync();
        await using var connection = new NpgsqlConnection(app.AppConnection);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("select count(*) from users"));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("select count(*) from sessions"));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("select count(*) from items"));
        await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("insert into users (display_name) values ('Eindringling')"));
    }

    [Fact]
    public async Task The_app_role_has_no_ddl_no_bypass_and_no_view_of_the_migration_ledger()
    {
        await using var connection = new NpgsqlConnection(app.AppConnection);
        await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("create table intruder (id int)"));
        await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("alter table items disable row level security"));
        await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("select * from schema_migrations"));
        Assert.False(await connection.ExecuteScalarAsync<bool>("select rolbypassrls or rolsuper or rolcreatedb or rolcreaterole from pg_roles where rolname = current_user"));
    }

    [Fact]
    public async Task Every_table_has_forced_row_level_security()
    {
        await using var owner = new NpgsqlConnection(app.OwnerConnection);
        var open = await owner.QueryAsync<string>("select relname from pg_class where relkind = 'r' and relnamespace = 'public'::regnamespace and not (relrowsecurity and relforcerowsecurity)");
        Assert.Empty(open);
    }

    [Fact]
    public async Task A_changed_migration_file_is_refused()
    {
        var copy = Directory.CreateTempSubdirectory("life-migrations-").FullName;
        foreach (var file in Directory.GetFiles(AppFixture.MigrationsDirectory))
        {
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        }

        Assert.Empty(await MigrationRunner.RunAsync(app.OwnerConnection, copy));
        await File.AppendAllTextAsync(Directory.GetFiles(copy)[0], "\n-- changed later\n");
        await Assert.ThrowsAsync<InvalidOperationException>(() => MigrationRunner.RunAsync(app.OwnerConnection, copy));
        Directory.Delete(copy, recursive: true);
    }

    [Theory]
    [InlineData(null, "Missing setting: db_app_connection")]
    [InlineData("short", "Setting too short: db_app_connection")]
    [InlineData("Host=db;Username=life_app;Password=changeme-changeme-changeme", "Setting is a placeholder: db_app_connection")]
    public void The_app_does_not_start_with_missing_short_or_placeholder_secrets(string? value, string message)
    {
        var directory = Directory.CreateTempSubdirectory("life-secrets-").FullName;
        File.WriteAllText(Path.Combine(directory, "enrollment_code"), new string('k', 48));
        File.WriteAllText(Path.Combine(directory, "anthropic_api_key"), new string('a', 48));
        if (value is not null)
        {
            File.WriteAllText(Path.Combine(directory, "db_app_connection"), value);
        }

        var error = Assert.Throws<InvalidOperationException>(() => SecretFiles.Load(directory));
        Assert.Equal(message, error.Message);
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void Sql_is_never_built_from_text()
    {
        var source = Path.Combine(AppFixture.RepositoryRoot, "src");
        var files = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var sqlWord = new Regex(@"\b(select|insert into|update|delete from|set_config)\b", RegexOptions.IgnoreCase);
        var offenders = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            // Interpolated strings, string.Format and "+" next to a string that contains SQL.
            foreach (Match match in Regex.Matches(text, "\\$@?\"\"\"[\\s\\S]*?\"\"\"|\\$@?\"(?:[^\"\\\\]|\\\\.)*\"|string\\.Format\\([^;]*;|\"(?:[^\"\\\\]|\\\\.)*\"\\s*\\+|\\+\\s*\"(?:[^\"\\\\]|\\\\.)*\""))
            {
                if (sqlWord.IsMatch(match.Value))
                {
                    offenders.Add($"{Path.GetFileName(file)}: {match.Value[..Math.Min(60, match.Value.Length)]}");
                }
            }
        }

        Assert.Empty(offenders);
    }
}
