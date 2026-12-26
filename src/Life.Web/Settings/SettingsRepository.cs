using System.Text;
using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Auth;
using Life.Web.Data;
using Microsoft.AspNetCore.WebUtilities;
using Npgsql;

namespace Life.Web.Settings;

public sealed record PasskeyRow(string Id, string? Name, DateTime CreatedAt, DateTime? LastUsedAt);

public sealed record NameRow(Guid Id, string Name, string Kind, string Origin, bool InPeople)
{
    /// <summary>Own names and names of people in the list stay protected for good.</summary>
    public bool Removable => Origin is "manual" or "learned" && !InPeople;
}

/// <summary>
/// The settings of one person: passkeys, names Claude never sees, sessions and the export.
/// Changes to sign-in need a fresh passkey confirmation of this very session.
/// </summary>
public sealed class SettingsRepository(Database database, TimeProvider time)
{
    public static readonly TimeSpan ConfirmFor = TimeSpan.FromMinutes(5);

    public static readonly IReadOnlyList<(string Code, string Name)> Kinds = [("person", "Person"), ("company", "Firma"), ("place", "Ort")];

    /// <summary>One fixed query per table; nothing is built from text. Passkeys, sessions, tokens, devices, the calendar copy and the vault stay out.</summary>
    private static readonly IReadOnlyDictionary<string, string> ExportQueries = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["area_rating_history"] = "select coalesce(json_agg(t), '[]'::json)::text from area_rating_history t where user_id = @UserId",
        ["area_ratings"] = "select coalesce(json_agg(t), '[]'::json)::text from area_ratings t where user_id = @UserId",
        ["assessments"] = "select coalesce(json_agg(t), '[]'::json)::text from assessments t where user_id = @UserId",
        ["bearings"] = "select coalesce(json_agg(t), '[]'::json)::text from bearings t where user_id = @UserId",
        ["body_days"] = "select coalesce(json_agg(t), '[]'::json)::text from body_days t where user_id = @UserId",
        ["body_settings"] = "select coalesce(json_agg(t), '[]'::json)::text from body_settings t where user_id = @UserId",
        ["challenge_days"] = "select coalesce(json_agg(t), '[]'::json)::text from challenge_days t where user_id = @UserId",
        ["challenge_jokers"] = "select coalesce(json_agg(t), '[]'::json)::text from challenge_jokers t where user_id = @UserId",
        ["challenge_life_tasks"] = "select coalesce(json_agg(t), '[]'::json)::text from challenge_life_tasks t where user_id = @UserId",
        ["challenge_marks"] = "select coalesce(json_agg(t), '[]'::json)::text from challenge_marks t where user_id = @UserId",
        ["challenge_standards"] = "select coalesce(json_agg(t), '[]'::json)::text from challenge_standards t where user_id = @UserId",
        ["challenges"] = "select coalesce(json_agg(t), '[]'::json)::text from challenges t where user_id = @UserId",
        ["checkins"] = "select coalesce(json_agg(t), '[]'::json)::text from checkins t where user_id = @UserId",
        ["coach_messages"] = "select coalesce(json_agg(t), '[]'::json)::text from coach_messages t where user_id = @UserId",
        ["coach_notes"] = "select coalesce(json_agg(t), '[]'::json)::text from coach_notes t where user_id = @UserId",
        ["coach_season_ideas"] = "select coalesce(json_agg(t), '[]'::json)::text from coach_season_ideas t where user_id = @UserId",
        ["compass"] = "select coalesce(json_agg(t), '[]'::json)::text from compass t where user_id = @UserId",
        ["contacts"] = "select coalesce(json_agg(t), '[]'::json)::text from contacts t where user_id = @UserId",
        ["corrections"] = "select coalesce(json_agg(t), '[]'::json)::text from corrections t where user_id = @UserId",
        ["feedback"] = "select coalesce(json_agg(t), '[]'::json)::text from feedback t where user_id = @UserId",
        ["focus_blocks"] = "select coalesce(json_agg(t), '[]'::json)::text from focus_blocks t where user_id = @UserId",
        ["items"] = "select coalesce(json_agg(t), '[]'::json)::text from items t where user_id = @UserId",
        ["lifeline"] = "select coalesce(json_agg(t), '[]'::json)::text from lifeline t where user_id = @UserId",
        ["meals"] = "select coalesce(json_agg(t), '[]'::json)::text from meals t where user_id = @UserId",
        ["milestones"] = "select coalesce(json_agg(t), '[]'::json)::text from milestones t where user_id = @UserId",
        ["money_bookings"] = "select coalesce(json_agg(t), '[]'::json)::text from money_bookings t where user_id = @UserId",
        ["money_items"] = "select coalesce(json_agg(t), '[]'::json)::text from money_items t where user_id = @UserId",
        ["money_pots"] = "select coalesce(json_agg(t), '[]'::json)::text from money_pots t where user_id = @UserId",
        ["money_profile"] = "select coalesce(json_agg(t), '[]'::json)::text from money_profile t where user_id = @UserId",
        ["music_tests"] = "select coalesce(json_agg(t), '[]'::json)::text from music_tests t where user_id = @UserId",
        ["people"] = "select coalesce(json_agg(t), '[]'::json)::text from people t where user_id = @UserId",
        ["projects"] = "select coalesce(json_agg(t), '[]'::json)::text from projects t where user_id = @UserId",
        ["protected_names"] = "select coalesce(json_agg(t), '[]'::json)::text from protected_names t where user_id = @UserId",
        ["push_settings"] = "select coalesce(json_agg(t), '[]'::json)::text from push_settings t where user_id = @UserId",
        ["rest_sessions"] = "select coalesce(json_agg(t), '[]'::json)::text from rest_sessions t where user_id = @UserId",
        ["routine_weeks"] = "select coalesce(json_agg(t), '[]'::json)::text from routine_weeks t where user_id = @UserId",
        ["routines"] = "select coalesce(json_agg(t), '[]'::json)::text from routines t where user_id = @UserId",
        ["season_goals"] = "select coalesce(json_agg(t), '[]'::json)::text from season_goals t where user_id = @UserId",
        ["seasons"] = "select coalesce(json_agg(t), '[]'::json)::text from seasons t where user_id = @UserId",
        ["sunday_hours"] = "select coalesce(json_agg(t), '[]'::json)::text from sunday_hours t where user_id = @UserId",
        ["training_plans"] = "select coalesce(json_agg(t), '[]'::json)::text from training_plans t where user_id = @UserId",
        ["week_starts"] = "select coalesce(json_agg(t), '[]'::json)::text from week_starts t where user_id = @UserId",
        ["workouts"] = "select coalesce(json_agg(t), '[]'::json)::text from workouts t where user_id = @UserId",
    };

    // ---------- Confirmation ----------

    /// <summary>After a fresh passkey of the same person: this session may change sign-in for five minutes.</summary>
    public Task<int> ConfirmAsync(string sessionHashHex, CancellationToken cancellationToken = default)
        => database.AsSessionAsync(sessionHashHex, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update sessions set confirmed_until = @Until where token_hash = decode(@Hash, 'hex')",
            new { Hash = sessionHashHex, Until = time.GetUtcNow().Add(ConfirmFor).ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public Task<bool> IsConfirmedAsync(string sessionHashHex, CancellationToken cancellationToken = default)
        => database.AsSessionAsync(sessionHashHex, (connection, transaction) => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "select coalesce((select confirmed_until > @Now from sessions where token_hash = decode(@Hash, 'hex')), false)",
            new { Hash = sessionHashHex, Now = time.GetUtcNow().ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    // ---------- Passkeys ----------

    public async Task<IReadOnlyList<PasskeyRow>> PasskeysAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var rows = await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(byte[] Id, string? Name, DateTime CreatedAt, DateTime? LastUsedAt)>(new CommandDefinition(
            "select credential_id, name, created_at, last_used_at from passkeys where user_id = @UserId order by created_at",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => new PasskeyRow(WebEncoders.Base64UrlEncode(r.Id), r.Name, r.CreatedAt, r.LastUsedAt))];
    }

    /// <summary>Removes a passkey after a fresh confirmation. The last one always stays, so the person never locks themselves out.</summary>
    public async Task<string?> RemovePasskeyAsync(Guid userId, string sessionHashHex, string? id, CancellationToken cancellationToken = default)
    {
        if (!await IsConfirmedAsync(sessionHashHex, cancellationToken).ConfigureAwait(false))
        {
            return "Bestätige zuerst mit deinem Passkey.";
        }

        byte[] credential;
        try
        {
            credential = WebEncoders.Base64UrlDecode(id ?? "");
        }
        catch (FormatException)
        {
            return "Diesen Passkey gibt es nicht.";
        }

        var removed = await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from passkeys where credential_id = @Id and user_id = @UserId and (select count(*) from passkeys where user_id = @UserId) > 1",
            new { UserId = userId, Id = credential }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return removed == 1 ? null : "Der letzte Passkey bleibt, sonst kommst du nicht mehr hinein.";
    }

    // ---------- Names Claude never sees ----------

    public async Task<IReadOnlyList<NameRow>> NamesAsync(Guid userId, CancellationToken cancellationToken = default)
        => [.. await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<NameRow>(new CommandDefinition(
            """
            select n.id as Id, n.name as Name, n.kind as Kind, n.origin as Origin,
                   exists (select 1 from people p where p.user_id = n.user_id and lower(p.name) = lower(n.name)) as InPeople
            from protected_names n where n.user_id = @UserId order by n.origin, lower(n.name)
            """,
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];

    public async Task<string?> AddNameAsync(Guid userId, string? name, string? kind, CancellationToken cancellationToken = default)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length is < 2 or > 80 || clean.Any(char.IsControl))
        {
            return "Schreib einen Namen mit zwei bis achtzig Zeichen.";
        }

        if (Kinds.All(k => k.Code != kind))
        {
            return "Wähl Person, Firma oder Ort.";
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, @Name, @Kind, 'manual') on conflict (user_id, name) do nothing",
            new { UserId = userId, Name = clean, Kind = kind }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>Removes a name the person added or the sorter learned. Own names and names of people in the list stay.</summary>
    public async Task<bool> RemoveNameAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            delete from protected_names n where n.id = @Id and n.user_id = @UserId and n.origin in ('manual', 'learned')
              and not exists (select 1 from people p where p.user_id = n.user_id and lower(p.name) = lower(n.name))
            """,
            new { UserId = userId, Id = id }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    // ---------- Sessions ----------

    /// <summary>Ends every session of the person, this one too. A stolen session ends with it.</summary>
    public Task<int> EndAllSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from sessions where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    // ---------- Export ----------

    /// <summary>Everything the person wrote and Life computed, as one JSON file, readable without this app.</summary>
    public async Task<byte[]> ExportAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var export = new JsonObject
        {
            ["format"] = "life.export.v1",
            ["exported_at"] = time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            export["user"] = JsonNode.Parse(await connection.ExecuteScalarAsync<string>(new CommandDefinition(
                "select json_build_object('display_name', display_name)::text from users where id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) ?? "{}");
            foreach (var (table, sql) in ExportQueries)
            {
                export[table] = JsonNode.Parse(await connection.ExecuteScalarAsync<string>(new CommandDefinition(sql, new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) ?? "[]");
            }

            return 0;
        }, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetBytes(export.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    /// <summary>The tables in the export, for the test that checks nothing secret is in it.</summary>
    public static IEnumerable<string> ExportTables => ExportQueries.Keys;
}
