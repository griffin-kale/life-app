using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Configuration;
using Life.Web.Data;

namespace Life.Web.Claude;

public enum ClaudeModel
{
    Fast,
    Standard,
    Deep,
}

/// <summary>What could not be done, in words the interface may show. Never text from a library or a foreign service.</summary>
public sealed class ClaudeUnavailableException(string publicMessage) : Exception(publicMessage);

/// <summary>The raw call to Anthropic. Replaced in tests. Everything it receives is already pseudonymous.</summary>
public interface IClaudeTransport
{
    Task<JsonObject> SendAsync(string maskedPrompt, ClaudeModel model, int maxTokens, CancellationToken cancellationToken);
}

/// <summary>
/// The only way to Claude. Every prompt passes the pseudonymizer first, so names of people, companies and places,
/// mail addresses, phone numbers and IBANs leave the server only as placeholders.
/// </summary>
public sealed class ClaudeClient(IClaudeTransport transport, Database database)
{
    public async Task<JsonObject> AskJsonAsync(Guid userId, string prompt, ClaudeModel model = ClaudeModel.Fast, int maxTokens = 900, CancellationToken cancellationToken = default)
    {
        // If the names cannot be read the call fails. Without the list, names would leave in clear text.
        var names = await ProtectedNamesAsync(userId, cancellationToken).ConfigureAwait(false);
        var pseudonymizer = new Pseudonymizer();
        var answer = await transport.SendAsync(pseudonymizer.Mask(prompt, names), model, maxTokens, cancellationToken).ConfigureAwait(false);
        return (JsonObject)pseudonymizer.Restore(answer)!;
    }

    public async Task<IReadOnlyList<ProtectedName>> ProtectedNamesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var rows = await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(string Name, string Kind)>(new CommandDefinition(
            "select name, kind from protected_names", transaction: transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => new ProtectedName(r.Name, r.Kind switch { "company" => NameKind.Company, "place" => NameKind.Place, _ => NameKind.Person }))];
    }
}

/// <summary>Anthropic's Messages API over plain HTTP. Claude answers through one forced tool, so a JSON object comes back.</summary>
public sealed class AnthropicTransport(HttpClient http, SecretFiles secrets, IConfiguration configuration, ILogger<AnthropicTransport> logger) : IClaudeTransport
{
    private static readonly Action<ILogger, int, string, Exception?> LogStatus =
        LoggerMessage.Define<int, string>(LogLevel.Warning, new EventId(1, "ClaudeStatus"), "Anthropic answered with {Status} for {Model}");

    public async Task<JsonObject> SendAsync(string maskedPrompt, ClaudeModel model, int maxTokens, CancellationToken cancellationToken)
    {
        var modelName = model switch
        {
            ClaudeModel.Deep => configuration["Claude:ModelDeep"] ?? "claude-opus-5-5",
            ClaudeModel.Standard => configuration["Claude:Model"] ?? "claude-sonnet-5-5",
            _ => configuration["Claude:ModelFast"] ?? "claude-haiku-5-5",
        };

        var body = new JsonObject
        {
            ["model"] = modelName,
            ["max_tokens"] = maxTokens,
            ["system"] = "Antworte ausschließlich, indem du das Werkzeug „ergebnis“ genau einmal aufrufst. Schreib keinen Text davor oder danach.",
            ["tools"] = new JsonArray(new JsonObject
            {
                ["name"] = "ergebnis",
                ["description"] = "Gib das Ergebnis genau im verlangten JSON-Format zurück.",
                ["input_schema"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = true },
            }),
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = "ergebnis" },
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = maskedPrompt }),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("https://api.anthropic.com/v1/messages"));
        request.Headers.Add("x-api-key", secrets.AnthropicApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            // Only the status code goes to the log, never content.
            LogStatus(logger, (int)response.StatusCode, modelName, null);
            throw new ClaudeUnavailableException((int)response.StatusCode is 401 or 403
                ? "Der Claude-Schlüssel gilt nicht mehr."
                : "Claude ist gerade nicht erreichbar.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (json.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var type) && type.GetString() == "tool_use"
                    && block.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object)
                {
                    return (JsonObject)JsonNode.Parse(input.GetRawText())!;
                }
            }
        }

        throw new ClaudeUnavailableException("Claude hat ohne Ergebnis geantwortet.");
    }
}
