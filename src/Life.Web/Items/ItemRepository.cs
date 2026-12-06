using Dapper;
using Life.Web.Data;

namespace Life.Web.Items;

public sealed class ItemDetail
{
    public Guid Id { get; set; }

    public string Text { get; set; } = "";

    public string Status { get; set; } = "";

    public bool OnToday { get; set; }

    public string? Category { get; set; }

    public string? Title { get; set; }

    public bool TitleLocked { get; set; }

    public string? NextStep { get; set; }

    public string? Note { get; set; }

    public DateOnly? DueOn { get; set; }

    public string? SortError { get; set; }

    /// <summary>What a list shows: the person's own title, else the next step, else Claude's title, else the text.</summary>
    public string Label => (TitleLocked ? Title : null) ?? NextStep ?? Title ?? Text;
}

/// <summary>One item of one person. Every statement also names the person, on top of row level security.</summary>
public sealed class ItemRepository(Database database)
{
    public Task<ItemDetail?> FindAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<ItemDetail>(new CommandDefinition(
            """
            select id as Id, text as Text, status as Status, on_today as OnToday, category as Category, title as Title, title_locked as TitleLocked,
              next_step as NextStep, note as Note, due_on as DueOn, sort_error as SortError
            from items where id = @ItemId and user_id = @UserId
            """,
            new { UserId = userId, ItemId = itemId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>The person's own title stays when Claude sorts the item again.</summary>
    public async Task<bool> SetTitleAsync(Guid userId, Guid itemId, string? title, CancellationToken cancellationToken = default)
    {
        var clean = ItemText.CleanTitle(title);
        if (clean is null)
        {
            return false;
        }

        return await RunAsync(userId, "update items set title = @Value, title_locked = true, updated_at = now() where id = @ItemId and user_id = @UserId",
            new { UserId = userId, ItemId = itemId, Value = clean }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The note belongs to the person. It never goes to Claude.</summary>
    public Task<bool> SetNoteAsync(Guid userId, Guid itemId, string? note, CancellationToken cancellationToken = default)
        => RunAsync(userId, "update items set note = @Value, updated_at = now() where id = @ItemId and user_id = @UserId",
            new { UserId = userId, ItemId = itemId, Value = ItemText.CleanNote(note) }, cancellationToken);

    public Task<bool> TakeOffTodayAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId, "update items set on_today = false, today_rank = null, updated_at = now() where id = @ItemId and user_id = @UserId and on_today",
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    /// <summary>Onto Today, at the end. Nothing is pushed away for it.</summary>
    public Task<bool> PutOnTodayAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId,
            """
            update items set on_today = true, updated_at = now(),
              today_rank = (select coalesce(max(today_rank), 0) + 1 from items where user_id = @UserId and on_today and id <> @ItemId)
            where id = @ItemId and user_id = @UserId and not on_today and status in ('new', 'sorted')
            """,
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    public Task<bool> ReopenAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId, "update items set status = 'sorted', done_at = null, updated_at = now() where id = @ItemId and user_id = @UserId and status = 'done'",
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    /// <summary>Hands the item back to the sorter.</summary>
    public Task<bool> SortAgainAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId, "update items set status = 'new', sort_error = null, sort_attempts = 0, updated_at = now() where id = @ItemId and user_id = @UserId and status in ('new', 'sorted')",
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    /// <summary>One place up (-1) or down (+1) on Today. At the edge the list stays as it is.</summary>
    public Task<bool> MoveAsync(Guid userId, Guid itemId, int by, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var ids = (await connection.QueryAsync<Guid>(new CommandDefinition(
                "select id from items where user_id = @UserId and on_today and status in ('new', 'sorted') order by today_rank nulls last, created_at for update",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
            var from = ids.IndexOf(itemId);
            var to = from + Math.Sign(by);
            if (from < 0 || to < 0 || to >= ids.Count || by == 0)
            {
                return false;
            }

            (ids[from], ids[to]) = (ids[to], ids[from]);
            for (var rank = 0; rank < ids.Count; rank++)
            {
                await connection.ExecuteAsync(new CommandDefinition("update items set today_rank = @Rank where id = @ItemId and user_id = @UserId",
                    new { UserId = userId, ItemId = ids[rank], Rank = rank + 1 }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    private async Task<bool> RunAsync(Guid userId, string sql, object parameters, CancellationToken cancellationToken)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;
}
