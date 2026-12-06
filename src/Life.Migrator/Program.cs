using Life.Migrator;

// Usage: Life.Migrator <secrets-directory> <migrations-directory>
//        Life.Migrator --new-push-key <secrets-directory>   writes vapid_private_key once, readable only by its owner
if (args.Length == 2 && args[0] == "--new-push-key")
{
    var target = Path.Combine(args[1], "vapid_private_key");
    if (File.Exists(target))
    {
        Console.Error.WriteLine("vapid_private_key exists already. Nothing changed.");
        return 1;
    }

    using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    var scalar = Convert.ToBase64String(key.ExportParameters(true).D!).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
    if (!OperatingSystem.IsWindows())
    {
        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    }

    await using (var file = new StreamWriter(target, System.Text.Encoding.ASCII, options))
    {
        await file.WriteAsync(scalar).ConfigureAwait(false);
    }

    Console.WriteLine("Written: vapid_private_key");
    return 0;
}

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
