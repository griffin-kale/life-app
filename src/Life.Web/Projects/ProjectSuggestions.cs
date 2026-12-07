using System.Globalization;
using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Claude;
using Life.Web.Compass;
using Life.Web.Data;

namespace Life.Web.Projects;

/// <summary>A possible project: an item the sorter called a project, or a standard of the running challenge.</summary>
public sealed record ProjectCandidate(string Title, Guid? ItemId, string NextStep);

/// <summary>
/// The first projects (Life 0.40): as long as a person has none, Life offers candidates. Claude may pick up to three that shrink
/// the bottleneck most; it sees titles, next steps and "Was gerade zählt", masked like every prompt. Without Claude the first three count.
/// </summary>
public sealed class ProjectSuggestions(Database database, ClaudeClient claude, CompassRepository compass, ProjectRepository projects)
{
    public const int MaxCandidates = 12;

    /// <summary>Candidates only while the person has no project at all.</summary>
    public async Task<IReadOnlyList<ProjectCandidate>> CandidatesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var rows = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition("select exists (select 1 from projects where user_id = @UserId)", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false))
            {
                return (Items: Enumerable.Empty<(Guid Id, string Title, string? Step)>(), Standards: Enumerable.Empty<string>());
            }

            var items = await connection.QueryAsync<(Guid Id, string Title, string? Step)>(new CommandDefinition(
                """
                select id, coalesce(title, left(text, 60)), next_step from items
                where user_id = @UserId and category = 'project' and status = 'sorted' and merged_into is null and project_id is null
                order by coalesce(leverage, 0) desc, created_at desc limit @Max
                """,
                new { UserId = userId, Max = MaxCandidates }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var standards = await connection.QueryAsync<string>(new CommandDefinition(
                """
                select s.name from challenge_standards s join challenges c on c.id = s.challenge_id and c.user_id = s.user_id
                where s.user_id = @UserId and c.ended_on is null order by s.position
                """,
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return (Items: items, Standards: standards);
        }, cancellationToken).ConfigureAwait(false);

        var list = rows.Items.Select(i => new ProjectCandidate(Cut(i.Title, ProjectRules.MaxName), i.Id, Cut(i.Step ?? "", ProjectRules.MaxNextStep))).ToList();
        foreach (var name in rows.Standards.Where(n => n.Trim().Length >= 2))
        {
            if (list.All(c => !string.Equals(c.Title, name.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(new ProjectCandidate(name.Trim(), null, ""));
            }
        }

        return [.. list.Take(MaxCandidates)];
    }

    private static string Cut(string text, int max) => text.Length > max ? text[..max].TrimEnd() : text;

    /// <summary>Up to three places in the list, most important first. Only valid, distinct places count.</summary>
    public async Task<IReadOnlyList<int>> PickAsync(Guid userId, IReadOnlyList<ProjectCandidate> candidates, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            return [];
        }

        var context = await compass.ContextLinesAsync(userId, cancellationToken).ConfigureAwait(false);
        var prompt = string.Join("\n\n", [
            "PROJEKTE VORSCHLAG",
            "Peter will höchstens drei Projekte gleichzeitig aktiv haben. Wähl aus den Kandidaten die drei, die seinen Engpass am stärksten verkleinern. Weniger als drei, wenn nur so wenige passen.",
            context.Count > 0 ? "Was gerade zählt:\n" + string.Join('\n', context) : "Ein Engpass ist nicht festgelegt.",
            "Kandidaten:\n" + string.Join('\n', candidates.Select((c, i) => $"{i}. {c.Title}{(c.NextStep.Length > 0 ? " | nächster Schritt: " + c.NextStep : "")}")),
            "Antworte nur mit JSON: {\"drei\": [Nummern, wichtigste zuerst]}",
        ]);
        try
        {
            var answer = await claude.AskJsonAsync(userId, prompt, ClaudeModel.Standard, 300, cancellationToken).ConfigureAwait(false);
            var picked = Places(answer["drei"], candidates.Count);
            if (picked.Count > 0)
            {
                return picked;
            }
        }
        catch (ClaudeUnavailableException)
        {
            // Without Claude the first three count.
        }

        return [.. Enumerable.Range(0, Math.Min(ProjectRules.Limit, candidates.Count))];
    }

    /// <summary>Whole numbers inside the list, each once, at most three.</summary>
    public static IReadOnlyList<int> Places(JsonNode? node, int count)
    {
        var places = new List<int>();
        foreach (var item in node as JsonArray ?? [])
        {
            if (item is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number
                && int.TryParse(value.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var place) && place < count && !places.Contains(place))
            {
                places.Add(place);
            }
        }

        return [.. places.Take(ProjectRules.Limit)];
    }

    /// <summary>
    /// Turns the chosen candidates into active projects (two hours a week to start) and hangs each item on its project.
    /// Null when the choice is empty, too large or no longer fits the list.
    /// </summary>
    public async Task<IReadOnlyList<Guid>?> AdoptAsync(Guid userId, IReadOnlyList<int> places, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(places);
        var candidates = await CandidatesAsync(userId, cancellationToken).ConfigureAwait(false);
        var chosen = places.Distinct().ToList();
        if (chosen.Count is 0 or > ProjectRules.Limit || chosen.Any(p => p < 0 || p >= candidates.Count))
        {
            return null;
        }

        var ids = new List<Guid>();
        foreach (var candidate in chosen.Select(p => candidates[p]))
        {
            var id = await projects.CreateAsync(userId, candidate.Title, "work", 2, candidate.NextStep.Length > 0 ? candidate.NextStep : null, active: true, cancellationToken).ConfigureAwait(false);
            if (candidate.ItemId is { } itemId)
            {
                await projects.AssignItemAsync(userId, itemId, id, cancellationToken).ConfigureAwait(false);
            }

            ids.Add(id);
        }

        return ids;
    }
}
