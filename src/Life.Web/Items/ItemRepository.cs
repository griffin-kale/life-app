using Dapper;
using Life.Web.Core;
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

    public string? Pile { get; set; }

    public Guid? ProjectId { get; set; }

    public string? PileReason { get; set; }

    public string? SortError { get; set; }

    public string? Url { get; set; }

    public string? Source { get; set; }

    public string Type { get; set; } = "thought";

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
              next_step as NextStep, note as Note, due_on as DueOn, sort_error as SortError, pile as Pile, pile_reason as PileReason, project_id as ProjectId,
              url as Url, source as Source, type as Type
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

    public Task<bool> TakeOffTodayAsync(Guid userId, Guid itemId, DateOnly today, CancellationToken cancellationToken = default)
        => MoveToPileAsync(userId, itemId, "week", today, cancellationToken);

    /// <summary>Onto Today, at the end. False when three things are open there already.</summary>
    public Task<bool> PutOnTodayAsync(Guid userId, Guid itemId, DateOnly today, CancellationToken cancellationToken = default)
        => MoveToPileAsync(userId, itemId, "now", today, cancellationToken);

    /// <summary>
    /// Moves an item by hand. "now" means onto the person's own list for today. Every move is a correction the sort run learns from;
    /// taking a move back within two minutes removes the correction instead of teaching the opposite.
    /// </summary>
    public Task<bool> MoveToPileAsync(Guid userId, Guid itemId, string pile, DateOnly today, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            if (!PileSorter.Piles.Contains(pile))
            {
                return false;
            }

            var before = await connection.QuerySingleOrDefaultAsync<(string? Pile, bool OnToday, string Status)>(new CommandDefinition(
                "select pile, on_today, status from items where id = @ItemId and user_id = @UserId for update", new { UserId = userId, ItemId = itemId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var from = before.OnToday ? "now" : before.Pile;
            if (before.Status is not ("new" or "sorted") || (pile == "now" ? before.OnToday : from == pile && !before.OnToday))
            {
                return false;
            }

            if (pile == "now")
            {
                await Places.LockAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false);
                if (!await Places.TodayHasRoomAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }

            await connection.ExecuteAsync(new CommandDefinition(
                """
                update items set pile = @Pile, manual_day = @Today, manual_pile = @Pile, updated_at = now(),
                  on_today = (@Pile = 'now'),
                  today_rank = case when @Pile = 'now' then (select coalesce(max(today_rank), 0) + 1 from items where user_id = @UserId and on_today and id <> @ItemId) end
                where id = @ItemId and user_id = @UserId
                """,
                new { UserId = userId, ItemId = itemId, Pile = pile, Today = today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

            var undone = await connection.ExecuteAsync(new CommandDefinition(
                """
                delete from corrections where id = (
                  select id from corrections where item_id = @ItemId and user_id = @UserId and created_at > now() - interval '2 minutes'
                    and to_pile is not distinct from @From and from_pile is not distinct from @Pile
                  order by created_at desc limit 1)
                """,
                new { UserId = userId, ItemId = itemId, From = from, Pile = pile }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (undone == 0)
            {
                await connection.ExecuteAsync(new CommandDefinition("insert into corrections (user_id, item_id, from_pile, to_pile) values (@UserId, @ItemId, @From, @Pile)",
                    new { UserId = userId, ItemId = itemId, From = from, Pile = pile }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <summary>Strikes an item: out of every list, kept in the record.</summary>
    public Task<bool> ArchiveAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId, "update items set status = 'archived', on_today = false, today_rank = null, pile = null, updated_at = now() where id = @ItemId and user_id = @UserId and status in ('new', 'sorted')",
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    public Task<bool> ReopenAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId, "update items set status = 'sorted', done_at = null, updated_at = now() where id = @ItemId and user_id = @UserId and status = 'done'",
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    /// <summary>Hands the item back to the sorter.</summary>
    public Task<bool> SortAgainAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId, "update items set status = 'new', sort_error = null, sort_attempts = 0, updated_at = now() where id = @ItemId and user_id = @UserId and status in ('new', 'sorted')",
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    /// <summary>Puts an item of Today at the top. Only the person does that; nothing else moves.</summary>
    public Task<bool> PutFirstAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => RunAsync(userId,
            """
            update items set today_rank = (select coalesce(min(today_rank), 0) - 1 from items where user_id = @UserId and on_today and id <> @ItemId), updated_at = now()
            where id = @ItemId and user_id = @UserId and on_today and status in ('new', 'sorted')
            """,
            new { UserId = userId, ItemId = itemId }, cancellationToken);

    /// <summary>
    /// Sets the order of Today as the person dragged it. Only a complete list of exactly the things the page shows counts
    /// (from before the limit of three more may stand behind them, they keep their order);
    /// anything else (a missing, foreign or doubled id) changes nothing, because the page was out of date.
    /// </summary>
    public Task<bool> OrderTodayAsync(Guid userId, IReadOnlyList<Guid> order, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            ArgumentNullException.ThrowIfNull(order);
            var open = (await connection.QueryAsync<Guid>(new CommandDefinition(
                "select id from items where user_id = @UserId and on_today and status in ('new', 'sorted') order by today_rank nulls last, created_at for update",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
            var shown = open.Take(CoreRules.MaxThings).ToHashSet();
            if (order.Count != shown.Count || order.Distinct().Count() != order.Count || !order.All(shown.Contains))
            {
                return false;
            }

            order = [.. order, .. open.Skip(CoreRules.MaxThings)];

            for (var rank = 0; rank < order.Count; rank++)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "update items set today_rank = @Rank, updated_at = now() where id = @Id and user_id = @UserId",
                    new { Id = order[rank], UserId = userId, Rank = rank + 1 }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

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
