using Dapper;
using Life.Web.Data;
using Microsoft.AspNetCore.Identity;

namespace Life.Web.Auth;

/// <summary>The person as ASP.NET Core Identity needs to see them for passkeys.</summary>
public sealed record LifeUser(Guid Id, string DisplayName);

/// <summary>
/// Passkeys in our own table. Identity only gets what its passkey handler needs,
/// everything else of its user store is deliberately not supported.
/// </summary>
public sealed class PasskeyStore(Database database) : IUserPasskeyStore<LifeUser>
{
    private const string SelectByCredential = """
        select credential_id as CredentialId, user_id as UserId, public_key as PublicKey, name as Name, sign_count as SignCount,
          transports as Transports, is_user_verified as IsUserVerified, is_backup_eligible as IsBackupEligible, is_backed_up as IsBackedUp,
          attestation_object as AttestationObject, client_data_json as ClientDataJson, created_at as CreatedAt
        from passkeys where credential_id = @CredentialId
        """;

    private const string SelectByUser = """
        select credential_id as CredentialId, user_id as UserId, public_key as PublicKey, name as Name, sign_count as SignCount,
          transports as Transports, is_user_verified as IsUserVerified, is_backup_eligible as IsBackupEligible, is_backed_up as IsBackedUp,
          attestation_object as AttestationObject, client_data_json as ClientDataJson, created_at as CreatedAt
        from passkeys where user_id = @UserId order by created_at
        """;

    public async Task<LifeUser?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentialId);
        var row = await database.InContextAsync([(DbContextKey.CredentialId, Convert.ToHexStringLower(credentialId))], (connection, transaction) =>
            connection.QuerySingleOrDefaultAsync<PasskeyRow>(new CommandDefinition(SelectByCredential, new { CredentialId = credentialId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return row is null ? null : new LifeUser(row.UserId, "");
    }

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(LifeUser user, byte[] credentialId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var row = await database.AsUserAsync(user.Id, (connection, transaction) =>
            connection.QuerySingleOrDefaultAsync<PasskeyRow>(new CommandDefinition(SelectByCredential, new { CredentialId = credentialId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return row?.ToInfo();
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(LifeUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var rows = await database.AsUserAsync(user.Id, (connection, transaction) =>
            connection.QueryAsync<PasskeyRow>(new CommandDefinition(SelectByUser, new { UserId = user.Id }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => r.ToInfo())];
    }

    public Task AddOrUpdatePasskeyAsync(LifeUser user, UserPasskeyInfo passkey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(passkey);
        return database.AsUserAsync(user.Id, (connection, transaction) => SaveAsync(connection, transaction, user.Id, passkey, cancellationToken), cancellationToken);
    }

    public Task RemovePasskeyAsync(LifeUser user, byte[] credentialId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return database.AsUserAsync(user.Id, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from passkeys where credential_id = @CredentialId and user_id = @UserId", new { CredentialId = credentialId, UserId = user.Id }, transaction, cancellationToken: cancellationToken)), cancellationToken);
    }

    /// <summary>Insert or update inside a transaction the caller owns.</summary>
    internal static Task<int> SaveAsync(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction, Guid userId, UserPasskeyInfo passkey, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into passkeys (credential_id, user_id, public_key, name, sign_count, transports, is_user_verified, is_backup_eligible, is_backed_up, attestation_object, client_data_json, created_at)
            values (@CredentialId, @UserId, @PublicKey, @Name, @SignCount, @Transports, @IsUserVerified, @IsBackupEligible, @IsBackedUp, @AttestationObject, @ClientDataJson, @CreatedAt)
            on conflict (credential_id) do update set
              sign_count = excluded.sign_count, is_user_verified = excluded.is_user_verified, is_backed_up = excluded.is_backed_up, name = coalesce(excluded.name, passkeys.name), last_used_at = now()
            where passkeys.user_id = excluded.user_id
            """,
            new
            {
                passkey.CredentialId,
                UserId = userId,
                passkey.PublicKey,
                passkey.Name,
                SignCount = (long)passkey.SignCount,
                Transports = passkey.Transports ?? [],
                passkey.IsUserVerified,
                passkey.IsBackupEligible,
                passkey.IsBackedUp,
                passkey.AttestationObject,
                passkey.ClientDataJson,
                CreatedAt = passkey.CreatedAt.ToUniversalTime(),
            }, transaction, cancellationToken: cancellationToken));

    public Task<string> GetUserIdAsync(LifeUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Task.FromResult(user.Id.ToString("D"));
    }

    public Task<string?> GetUserNameAsync(LifeUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Task.FromResult<string?>(user.Id.ToString("D"));
    }

    public Task<LifeUser?> FindByIdAsync(string userId, CancellationToken cancellationToken)
        => Task.FromResult(Guid.TryParseExact(userId, "D", out var id) ? new LifeUser(id, "") : null);

    public Task SetUserNameAsync(LifeUser user, string? userName, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<string?> GetNormalizedUserNameAsync(LifeUser user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task SetNormalizedUserNameAsync(LifeUser user, string? normalizedName, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IdentityResult> CreateAsync(LifeUser user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IdentityResult> UpdateAsync(LifeUser user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IdentityResult> DeleteAsync(LifeUser user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<LifeUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Dispose()
    {
    }

    private sealed class PasskeyRow
    {
        public byte[] CredentialId { get; set; } = [];

        public Guid UserId { get; set; }

        public byte[] PublicKey { get; set; } = [];

        public string? Name { get; set; }

        public long SignCount { get; set; }

        public string[]? Transports { get; set; }

        public bool IsUserVerified { get; set; }

        public bool IsBackupEligible { get; set; }

        public bool IsBackedUp { get; set; }

        public byte[] AttestationObject { get; set; } = [];

        public byte[] ClientDataJson { get; set; } = [];

        public DateTime CreatedAt { get; set; }

        public UserPasskeyInfo ToInfo() => new(CredentialId, PublicKey, new DateTimeOffset(CreatedAt, TimeSpan.Zero), (uint)SignCount, Transports, IsUserVerified, IsBackupEligible, IsBackedUp, AttestationObject, ClientDataJson) { Name = Name };
    }
}
