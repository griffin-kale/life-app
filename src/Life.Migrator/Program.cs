using Life.Migrator;

// Usage: Life.Migrator <secrets-directory> <migrations-directory>
// The owner connection string is read from the file "db_owner_connection". It never comes from the environment.
var secretsDirectory = args.Length > 0 ? args[0] : "/run/secrets";
var migrationsDirectory = args.Length > 1 ? args[1] : "db/migrations";
var secretFile = Path.Combine(secretsDirectory, "db_owner_connection");

if (!File.Exists(secretFile))
{
    Console.Error.WriteLine("Missing setting: db_owner_connection");
    return 1;
}

var connectionString = (await File.ReadAllTextAsync(secretFile).ConfigureAwait(false)).Trim();
if (connectionString.Length < 32)
{
    Console.Error.WriteLine("Setting too short: db_owner_connection");
    return 1;
}

var applied = await MigrationRunner.RunAsync(connectionString, migrationsDirectory).ConfigureAwait(false);
Console.WriteLine(applied.Count == 0 ? "Nothing to apply." : $"Applied: {string.Join(", ", applied)}");
return 0;
