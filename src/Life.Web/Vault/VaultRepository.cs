using Dapper;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Vault;

public sealed record VaultHead(string Salt, int Iterations, string PassBlock, string RecoveryBlock);

public sealed record VaultBlock(Guid Id, string Block, DateTime ChangedAt);

/// <summary>
/// The vault of one person. Opaque blocks and wrapped keys only. Every read and write needs the lock of this session open;
/// each use keeps it open five more minutes.
/// </summary>
public sealed class VaultRepository(Database database, BerlinClock clock, TimeProvider time)
{
    /// <summary>Opens the lock for this session. Called only after a fresh passkey confirmation of the same person.</summary>
    public Task<int> OpenAsync(string sessionHashHex, CancellationToken cancellationToken = default)
        => database.AsSessionAsync(sessionHashHex, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update sessions set vault_open_until = @Until where token_hash = decode(@Hash, 'hex')",
            new { Hash = sessionHashHex, Until = time.GetUtcNow().Add(VaultRules.OpenFor).ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public Task<int> CloseAsync(string sessionHashHex, CancellationToken cancellationToken = default)
        => database.AsSessionAsync(sessionHashHex, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update sessions set vault_open_until = null where token_hash = decode(@Hash, 'hex')", new { Hash = sessionHashHex }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>True when the lock of this session is open; then it stays open five more minutes.</summary>
    public async Task<bool> TouchAsync(string sessionHashHex, CancellationToken cancellationToken = default)
        => await database.AsSessionAsync(sessionHashHex, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update sessions set vault_open_until = @Until where token_hash = decode(@Hash, 'hex') and vault_open_until > @Now",
            new { Hash = sessionHashHex, Now = time.GetUtcNow().ToUniversalTime(), Until = time.GetUtcNow().Add(VaultRules.OpenFor).ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    public Task<VaultHead?> HeadAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<VaultHead>(new CommandDefinition(
            "select salt as Salt, iterations as Iterations, pass_block as PassBlock, recovery_block as RecoveryBlock from vaults where user_id = @UserId",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Sets the vault up once. False when one exists or the form is wrong.</summary>
    public async Task<bool> CreateAsync(Guid userId, VaultHead head, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(head);
        if (!VaultRules.SaltOk(head.Salt) || !VaultRules.IterationsOk(head.Iterations) || !VaultRules.BlockOk(head.PassBlock, VaultRules.KeyBlockMax) || !VaultRules.BlockOk(head.RecoveryBlock, VaultRules.KeyBlockMax))
        {
            return false;
        }

        return await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into vaults (user_id, salt, iterations, pass_block, recovery_block) values (@UserId, @Salt, @Iterations, @PassBlock, @RecoveryBlock) on conflict do nothing",
            new { UserId = userId, head.Salt, head.Iterations, head.PassBlock, head.RecoveryBlock }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>A new passphrase, for example after opening with the recovery key. The content key stays the same.</summary>
    public async Task<bool> NewPassphraseAsync(Guid userId, string? salt, int iterations, string? passBlock, CancellationToken cancellationToken = default)
        => VaultRules.SaltOk(salt) && VaultRules.IterationsOk(iterations) && VaultRules.BlockOk(passBlock, VaultRules.KeyBlockMax)
            && await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                "update vaults set salt = @Salt, iterations = @Iterations, pass_block = @PassBlock where user_id = @UserId",
                new { UserId = userId, Salt = salt, Iterations = iterations, PassBlock = passBlock }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    /// <summary>Passphrase and recovery key lost: everything goes. Only on explicit request.</summary>
    public Task<int> ClearAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from vaults where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<IReadOnlyList<VaultBlock>> BlocksAsync(Guid userId, CancellationToken cancellationToken = default)
        => [.. await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<VaultBlock>(new CommandDefinition(
            "select id as Id, block as Block, changed_at as ChangedAt from vault_blocks where user_id = @UserId order by changed_at desc",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];

    /// <summary>A new block. Null when the form is wrong, the vault does not exist or it is full.</summary>
    public Task<Guid?> AddAsync(Guid userId, string? block, CancellationToken cancellationToken = default)
        => !VaultRules.BlockOk(block)
            ? Task.FromResult<Guid?>(null)
            : database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
                """
                insert into vault_blocks (user_id, block)
                select @UserId, @Block where exists (select 1 from vaults where user_id = @UserId)
                  and (select count(*) from vault_blocks where user_id = @UserId) < @Max
                returning id
                """,
                new { UserId = userId, Block = block, Max = VaultRules.MaxEntries }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<bool> ChangeAsync(Guid userId, Guid id, string? block, CancellationToken cancellationToken = default)
        => VaultRules.BlockOk(block) && await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update vault_blocks set block = @Block, changed_at = now() where id = @Id and user_id = @UserId",
            new { UserId = userId, Id = id, Block = block }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    public async Task<bool> RemoveAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from vault_blocks where id = @Id and user_id = @UserId", new { UserId = userId, Id = id }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    /// <summary>The evening question was answered today. Only a date, no content.</summary>
    public Task<int> AnsweredAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update vaults set last_answered = @Today where user_id = @UserId", new { UserId = userId, Today = clock.Today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>A neutral hint from 18 o'clock when the vault exists and today's question is still open. No content, only a date.</summary>
    public async Task<bool> QuestionOpenAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var last = await database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<(bool Exists, DateTime? Last)>(new CommandDefinition(
            "select true, last_answered from vaults where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return last.Exists && (last.Last is null || DateOnly.FromDateTime(last.Last.Value) != clock.Today) && clock.MinuteOfDay >= 18 * 60;
    }
}
