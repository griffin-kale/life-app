using Dapper;
using Life.Web.Claude;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;

namespace Life.Web.Money;

public sealed class Pot
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string Kind { get; set; } = "week";

    public long AmountCents { get; set; }

    public long BalanceCents { get; set; }

    public DateOnly StartsOn { get; set; }
}

public sealed record WeekPot(Pot Pot, long Spent, long Carry, PotState State);

public sealed record ChildPot(Pot Pot, long Credit);

public sealed record Booking(Guid Id, DateOnly Day, long Cents, string Text, string? PotName);

public sealed record MoneyItem(Guid Id, string Kind, string Name, long Cents);

public sealed record MoneyOverview(
    DateOnly Today, IReadOnlyList<WeekPot> Week, IReadOnlyList<ChildPot> Children, IReadOnlyList<Pot> Savings,
    IReadOnlyList<Booking> Bookings, IReadOnlyList<MoneyItem> Items, MoneyProfile Profile, IReadOnlyList<MoneyStep> Steps)
{
    public MoneyStep Current => MoneyRules.Current(Steps);

    public IReadOnlyList<string> Warnings => [.. Week.Where(w => w.State.Over).Select(w => $"Topf „{w.Pot.Name}“ ist diese Woche {MoneyRules.Euro(-w.State.Rest)} über dem Rahmen.")];
}

/// <summary>
/// Money of one person. Amounts stay in Life. To pick a pot Claude sees the words of a spending and the pot names, never an amount.
/// </summary>
public sealed class MoneyRepository(Database database, ClaudeClient claude, BerlinClock clock)
{
    public async Task<MoneyOverview> OverviewAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var monday = MoneyRules.Monday(today);
        var before = monday.AddDays(-7);
        return await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            CommandDefinition Query(string sql) => new(sql, new { UserId = userId, Monday = monday.ToDateTime(TimeOnly.MinValue), Before = before.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken);
            var pots = (await connection.QueryAsync<Pot>(Query(
                """
                select id as Id, name as Name, kind as Kind, amount_cents as AmountCents, balance_cents as BalanceCents, starts_on as StartsOn
                from money_pots where user_id = @UserId and active order by kind, position, name, id
                """)).ConfigureAwait(false)).ToList();
            var sums = (await connection.QueryAsync<(Guid PotId, long This, long Last, long All)>(Query(
                """
                select pot_id, coalesce(sum(cents) filter (where day >= @Monday), 0), coalesce(sum(cents) filter (where day >= @Before and day < @Monday), 0), coalesce(sum(cents), 0)
                from money_bookings where user_id = @UserId and pot_id is not null group by pot_id
                """)).ConfigureAwait(false)).ToDictionary(s => s.PotId);
            var bookings = (await connection.QueryAsync<Booking>(Query(
                """
                select b.id as Id, b.day as Day, b.cents::bigint as Cents, b.text as Text, p.name as PotName
                from money_bookings b left join money_pots p on p.id = b.pot_id
                where b.user_id = @UserId and b.day >= @Before order by b.day desc, b.created_at desc limit 40
                """)).ConfigureAwait(false)).ToList();
            var items = (await connection.QueryAsync<MoneyItem>(Query(
                "select id as Id, kind as Kind, name as Name, cents::bigint as Cents from money_items where user_id = @UserId order by kind, name, id")).ConfigureAwait(false)).ToList();
            var profile = await connection.QuerySingleOrDefaultAsync<(long Reserve, long Rate, short Months)?>(Query(
                "select reserve_cents, savings_rate_cents::bigint, buffer_months from money_profile where user_id = @UserId")).ConfigureAwait(false);

            var weekday = MoneyRules.Weekday(today);
            var week = pots.Where(p => p.Kind == "week").Select(p =>
            {
                var s = sums.GetValueOrDefault(p.Id);
                // Carry only when the pot already existed last week.
                var carry = p.StartsOn < monday ? Math.Max(0, p.AmountCents - s.Last) : 0;
                return new WeekPot(p, s.This, carry, MoneyRules.State(p.AmountCents, s.This, carry, weekday));
            }).ToList();
            var children = pots.Where(p => p.Kind == "child").Select(p => new ChildPot(p, MoneyRules.Allowance(p.AmountCents, p.StartsOn, today, sums.GetValueOrDefault(p.Id).All))).ToList();
            var moneyProfile = new MoneyProfile(
                items.Where(i => i.Kind == "income").Sum(i => i.Cents),
                items.Where(i => i.Kind == "fixed").Sum(i => i.Cents),
                week.Sum(w => w.Pot.AmountCents),
                [.. items.Where(i => i.Kind == "debt").Select(i => (i.Name, i.Cents))],
                profile?.Reserve ?? 0, profile?.Rate ?? 0, profile?.Months ?? 12);
            return new MoneyOverview(today, week, children, [.. pots.Where(p => p.Kind == "savings")], bookings, items, moneyProfile, MoneyRules.Steps(moneyProfile));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps a spending like "12,50 Bäcker". Without a chosen pot: the only pot, or the one Claude picks from the words alone, else the first.
    /// Returns a sentence for the person when nothing was kept.
    /// </summary>
    public async Task<string?> SpendAsync(Guid userId, string? text, Guid? potId, CancellationToken cancellationToken = default)
    {
        if (MoneyRules.ParseAmount(text) is not { } parsed)
        {
            return "Schreib einen Betrag dazu, zum Beispiel „12,50 Bäcker“.";
        }

        var pots = (await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(Guid Id, string Name, string Kind)>(new CommandDefinition(
            "select id, name, kind from money_pots where user_id = @UserId and active and kind in ('week', 'child') order by position, name, id",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)).ToList();
        if (potId is { } chosen && pots.All(p => p.Id != chosen))
        {
            return "Diesen Topf gibt es nicht.";
        }

        // Life picks only among the weekly pots. Pocket money pots carry a child's name, so they never go to Claude and are only chosen by hand.
        var week = pots.Where(p => p.Kind == "week").ToList();
        var pot = potId;
        if (pot is null && week.Count == 1)
        {
            pot = week[0].Id;
        }
        else if (pot is null && week.Count > 1)
        {
            var names = week.Select(p => p.Name).ToList();
            string? picked;
            try
            {
                picked = MoneyRules.CheckPot(await claude.AskJsonAsync(userId, MoneyRules.PotPrompt(parsed.What, names), ClaudeModel.Fast, 100, cancellationToken).ConfigureAwait(false), names);
            }
            catch (Exception error) when (error is ClaudeUnavailableException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                picked = null;
            }

            pot = week.FirstOrDefault(p => p.Name == picked, week[0]).Id;
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into money_bookings (user_id, day, cents, text, pot_id) values (@UserId, @Day, @Cents, @Text, @PotId)",
            new { UserId = userId, Day = clock.Today.ToDateTime(TimeOnly.MinValue), parsed.Cents, Text = ProjectRules.Clean(parsed.What, 120), PotId = pot }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return null;
    }

    public Task<int> DeleteBookingAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from money_bookings where id = @Id and user_id = @UserId", new { UserId = userId, Id = id }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>A new pot. Week: amount per week. Savings: goal, with what is there already. Child: pocket money per week from today.</summary>
    public async Task<string?> AddPotAsync(Guid userId, string? kind, string? name, string? amount, string? balance, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(name, 40);
        if (kind is not ("week" or "savings" or "child") || clean.Length == 0)
        {
            return "Gib dem Topf einen Namen.";
        }

        if (MoneyRules.Cents(amount) is not { } cents)
        {
            return "Trag einen Betrag ein, zum Beispiel 150 oder 12,50.";
        }

        var start = MoneyRules.Cents(balance, 1_000_000_000) ?? 0;
        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into money_pots (user_id, name, kind, amount_cents, balance_cents, starts_on, position)
            values (@UserId, @Name, @Kind, @Amount, @Balance, @Today, (select coalesce(max(position), 0) + 1 from money_pots where user_id = @UserId))
            """,
            new { UserId = userId, Name = clean, Kind = kind, Amount = (int)cents, Balance = kind == "savings" ? (int)start : 0, Today = clock.Today.ToDateTime(TimeOnly.MinValue) },
            transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>What lies in a savings pot now.</summary>
    public Task<int> SetBalanceAsync(Guid userId, Guid potId, string? balance, CancellationToken cancellationToken = default)
        => MoneyRules.Cents(balance, 1_000_000_000) is not { } cents && !string.Equals(balance?.Trim(), "0", StringComparison.Ordinal)
            ? Task.FromResult(0)
            : database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                "update money_pots set balance_cents = @Cents where id = @Id and user_id = @UserId and kind = 'savings'",
                new { UserId = userId, Id = potId, Cents = (int)(MoneyRules.Cents(balance, 1_000_000_000) ?? 0) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>A pot leaves the overview. Its spendings stay.</summary>
    public Task<int> RemovePotAsync(Guid userId, Guid potId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update money_pots set active = false where id = @Id and user_id = @UserId", new { UserId = userId, Id = potId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<string?> AddItemAsync(Guid userId, string? kind, string? name, string? amount, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(name, 60);
        if (MoneyRules.ItemKinds.All(k => k.Code != kind) || clean.Length == 0)
        {
            return "Gib dem Posten einen Namen.";
        }

        if (MoneyRules.Cents(amount, 100_000_000) is not { } cents)
        {
            return "Trag einen Betrag ein, zum Beispiel 1.200 oder 49,90.";
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into money_items (user_id, kind, name, cents) values (@UserId, @Kind, @Name, @Cents)",
            new { UserId = userId, Kind = kind, Name = clean, Cents = (int)cents }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return null;
    }

    public Task<int> RemoveItemAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from money_items where id = @Id and user_id = @UserId", new { UserId = userId, Id = id }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Reserve, monthly savings and the buffer in months. Empty fields count as zero.</summary>
    public async Task<string?> SetProfileAsync(Guid userId, string? reserve, string? rate, int months, CancellationToken cancellationToken = default)
    {
        long? Read(string? text, long max) => string.IsNullOrWhiteSpace(text) || text.Trim() == "0" ? 0 : MoneyRules.Cents(text, max);
        if (Read(reserve, 100_000_000_000) is not { } reserveCents || Read(rate, 100_000_000) is not { } rateCents || !MoneyRules.BufferChoices.Contains(months))
        {
            return "Trag Beträge wie 5.000 oder 450 ein.";
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into money_profile (user_id, reserve_cents, savings_rate_cents, buffer_months) values (@UserId, @Reserve, @Rate, @Months)
            on conflict (user_id) do update set reserve_cents = excluded.reserve_cents, savings_rate_cents = excluded.savings_rate_cents, buffer_months = excluded.buffer_months
            """,
            new { UserId = userId, Reserve = reserveCents, Rate = (int)rateCents, Months = (short)months }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>For the coach later: counts only, no amounts.</summary>
    public async Task<string> SummaryAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var overview = await OverviewAsync(userId, cancellationToken).ConfigureAwait(false);
        return overview.Week.Count == 0
            ? ""
            : $"Geld diese Woche: {overview.Week.Count(w => !w.State.Over)} von {overview.Week.Count} Töpfen im Rahmen. Stufe im Plan: {overview.Current.Number} von 7 ({overview.Current.Title}).";
    }
}
