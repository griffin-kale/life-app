using Dapper;
using Life.Web.Data;

namespace Life.Web.Settings;

public sealed record FeedbackEntry(Guid Id, string Kind, string Area, string Weight, string? Text, string Status, DateTime CreatedAt);

/// <summary>Feedback about Life: all by tapping, own words on top. It stays in Life's database; nothing goes to another service.</summary>
public sealed class FeedbackRepository(Database database)
{
    public const int MaxText = 2000;

    public static readonly IReadOnlyList<(string Code, string Name)> Kinds = [("bug", "Fehler"), ("improvement", "Verbesserung"), ("idea", "Idee")];

    public static readonly IReadOnlyList<string> Areas = ["Heute", "Plan", "Woche", "Körper", "Ruhe", "Geld", "Menschen", "Coach", "Mitteilungen", "Anmeldung", "Sonstiges"];

    public static readonly IReadOnlyList<(string Code, string Name)> Weights = [("minor", "stört kaum"), ("annoying", "nervt"), ("blocking", "blockiert mich")];

    public static readonly IReadOnlyDictionary<string, string> Statuses = new Dictionary<string, string>
    {
        ["new"] = "eingegangen", ["planned"] = "geplant", ["done"] = "erledigt", ["declined"] = "nicht geplant",
    };

    public async Task<string?> AddAsync(Guid userId, string? kind, string? area, string? weight, string? text, CancellationToken cancellationToken = default)
    {
        if (Kinds.All(k => k.Code != kind) || !Areas.Contains(area ?? "") || Weights.All(w => w.Code != weight))
        {
            return "Tipp an, was es ist, wo und wie sehr.";
        }

        var clean = (text ?? "").Trim();
        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into feedback (user_id, kind, area, weight, text) values (@UserId, @Kind, @Area, @Weight, @Text)",
            new { UserId = userId, Kind = kind, Area = area, Weight = weight, Text = clean.Length == 0 ? null : clean.Length > MaxText ? clean[..MaxText] : clean },
            transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task<IReadOnlyList<FeedbackEntry>> RecentAsync(Guid userId, CancellationToken cancellationToken = default)
        => [.. await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<FeedbackEntry>(new CommandDefinition(
            "select id as Id, kind as Kind, area as Area, weight as Weight, text as Text, status as Status, created_at as CreatedAt from feedback where user_id = @UserId order by created_at desc limit 8",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];
}
