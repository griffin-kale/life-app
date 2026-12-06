using System.Security.Cryptography;
using Dapper;
using Life.Web.Data;
using Microsoft.AspNetCore.WebUtilities;

namespace Life.Web.Auth;

public sealed record Ceremony(string Kind, string State, Guid? PendingUserId, string? PendingDisplayName);

/// <summary>
/// Keeps the server side of one running passkey sign-in or enrolment: five minutes, usable once.
/// The browser only holds a random value in a cookie, the database only its hash.
/// </summary>
public sealed class CeremonyStore(Database database, TimeProvider clock)
{
    public const string CookieName = "__Host-life-ceremony";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public async Task<string> BeginAsync(Ceremony ceremony, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ceremony);
        var value = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var hash = Hash(value);
        await database.InContextAsync([(DbContextKey.CeremonyHash, Convert.ToHexStringLower(hash))], (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into passkey_ceremonies (id_hash, kind, state, pending_user_id, pending_display_name, created_at) values (@Hash, @Kind, @State, @PendingUserId, @PendingDisplayName, @Now)",
            new { Hash = hash, ceremony.Kind, ceremony.State, ceremony.PendingUserId, ceremony.PendingDisplayName, Now = clock.GetUtcNow() }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return value;
    }

    /// <summary>Returns the ceremony once and removes it. Null when unknown, of another kind or older than five minutes.</summary>
    public async Task<Ceremony?> TakeAsync(string? cookieValue, string kind, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(cookieValue) || cookieValue.Length != 43)
        {
            return null;
        }

        var hash = Hash(cookieValue);
        var row = await database.InContextAsync([(DbContextKey.CeremonyHash, Convert.ToHexStringLower(hash))], (connection, transaction) => connection.QuerySingleOrDefaultAsync<CeremonyRow>(new CommandDefinition(
            "delete from passkey_ceremonies where id_hash = @Hash returning kind as Kind, state as State, pending_user_id as PendingUserId, pending_display_name as PendingDisplayName, created_at as CreatedAt",
            new { Hash = hash }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (row is null || !string.Equals(row.Kind, kind, StringComparison.Ordinal) || clock.GetUtcNow() - new DateTimeOffset(row.CreatedAt, TimeSpan.Zero) > Lifetime)
        {
            return null;
        }

        return new Ceremony(row.Kind, row.State, row.PendingUserId, row.PendingDisplayName);
    }

    private static byte[] Hash(string value) => SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(value));

    private sealed class CeremonyRow
    {
        public string Kind { get; set; } = "";

        public string State { get; set; } = "";

        public Guid? PendingUserId { get; set; }

        public string? PendingDisplayName { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
