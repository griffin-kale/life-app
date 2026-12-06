using Dapper;
using Life.Web.Data;

namespace Life.Web.Log;

public sealed record LogEntry(Guid Id, string Text, string? Title, string Type, string Status, DateTime CreatedAt);

/// <summary>
/// The logbook: everything the person captured, newest first, with a search over text, title, note and core idea.
/// The search term is a parameter and its wildcards are escaped; nothing is built from the text.
/// </summary>
public sealed class LogRepository(Database database)
{
    public const int Limit = 200;
    public const int MaxQuery = 100;

    public static readonly IReadOnlyList<(string Code, string Name)> Filters =
    [
        ("", "Alle"), ("thought", "Gedanken"), ("quote", "Zitate"), ("video", "Videos"), ("book", "Bücher"), ("link", "Artikel"), ("done", "Erledigt"), ("archived", "Archiviert"),
    ];

    public static readonly IReadOnlyDictionary<string, string> TypeNames = new Dictionary<string, string>
    {
        ["thought"] = "Gedanke", ["quote"] = "Zitat", ["video"] = "Video", ["book"] = "Buch", ["link"] = "Artikel",
    };

    /// <summary>LIKE pattern for a term: backslash, percent and underscore count as themselves.</summary>
    public static string Pattern(string term) => "%" + term.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";

    public async Task<IReadOnlyList<LogEntry>> SearchAsync(Guid userId, string? query, string? filter, CancellationToken cancellationToken = default)
    {
        var term = (query ?? "").Trim();
        if (term.Length > MaxQuery)
        {
            term = term[..MaxQuery];
        }

        var known = Filters.Any(f => f.Code == filter) ? filter! : "";
        return [.. await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<LogEntry>(new CommandDefinition(
            """
            select id as Id, text as Text, title as Title, type as Type, status as Status, created_at as CreatedAt from items
            where user_id = @UserId and merged_into is null
              and case @Filter
                    when 'done' then status = 'done'
                    when 'archived' then status = 'archived'
                    when '' then status <> 'archived'
                    else type = @Filter and status <> 'archived'
                  end
              and (@Term = '' or text ilike @Pattern escape '\' or title ilike @Pattern escape '\' or note ilike @Pattern escape '\' or core_idea ilike @Pattern escape '\')
            order by created_at desc limit @Limit
            """,
            new { UserId = userId, Filter = known, Term = term, Pattern = Pattern(term), Limit }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];
    }
}
