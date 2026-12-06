using System.Security.Cryptography;
using Npgsql;

namespace Life.Migrator;

/// <summary>
/// Applies db/migrations/*.sql in name order, each in its own transaction.
/// An applied file never changes: its checksum is stored and compared on every run.
/// </summary>
public static class MigrationRunner
{
    private const string CreateLedger = """
        create table if not exists schema_migrations (
          name text primary key,
          checksum text not null,
          applied_at timestamptz not null default now()
        );
        alter table schema_migrations enable row level security;
        alter table schema_migrations force row level security;
        do $$
        begin
          if not exists (select 1 from pg_policies where tablename = 'schema_migrations' and policyname = 'owner_only') then
            execute format('create policy owner_only on schema_migrations to %I using (true) with check (true)', current_user);
          end if;
        end $$;
        """;

    public static async Task<IReadOnlyList<string>> RunAsync(string ownerConnectionString, string migrationsDirectory, CancellationToken cancellationToken = default)
    {
        var files = Directory.GetFiles(migrationsDirectory, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
        var applied = new List<string>();

        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // One runner at a time, held for the whole session.
        await using (var lockCommand = new NpgsqlCommand("select pg_advisory_lock(871204)", connection))
        {
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var ledger = new NpgsqlCommand(CreateLedger, connection))
        {
            await ledger.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var sql = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
            var checksum = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false)));

            string? known;
            await using (var lookup = new NpgsqlCommand("select checksum from schema_migrations where name = @Name", connection))
            {
                lookup.Parameters.AddWithValue("Name", name);
                known = (string?)await lookup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }

            if (known is not null)
            {
                if (!string.Equals(known, checksum, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Migration {name} was changed after it was applied. Add a new file instead.");
                }

                continue;
            }

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
#pragma warning disable CA2100 // The text is a reviewed migration file from the repository, never user input.
            await using (var run = new NpgsqlCommand(sql, connection, transaction))
#pragma warning restore CA2100
            {
                await run.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var record = new NpgsqlCommand("insert into schema_migrations (name, checksum) values (@Name, @Checksum)", connection, transaction))
            {
                record.Parameters.AddWithValue("Name", name);
                record.Parameters.AddWithValue("Checksum", checksum);
                await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            applied.Add(name);
        }

        return applied;
    }
}
