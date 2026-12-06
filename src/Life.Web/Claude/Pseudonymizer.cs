using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Life.Web.Claude;

public enum NameKind
{
    Person,
    Company,
    Place,
}

public sealed record ProtectedName(string Name, NameKind Kind);

/// <summary>
/// Pseudonyms before every call to Claude. Known names of people, companies and places become placeholders
/// like [Person 1]; mail addresses, phone numbers and IBANs become [E-Mail 1], [Telefon 1], [IBAN 1].
/// The answer gets the real names back. Pure, without a database, so tests check it directly.
/// </summary>
public sealed partial class Pseudonymizer
{
    private readonly Dictionary<string, string> originals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> placeholders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> counters = new(StringComparer.Ordinal);

    [GeneratedRegex(@"[\p{L}\p{N}._%+-]+@[\p{L}\p{N}.-]+\.[\p{L}]{2,}")]
    private static partial Regex Mail();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]{4}){3,7}(?:[ ]?[A-Z0-9]{1,4})?\b")]
    private static partial Regex Iban();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:\+\d{1,3}[ /-]?|0)\d{2,5}[ /-]?\d{3,}(?:[ -]?\d{2,})*(?![\p{L}\p{N}])")]
    private static partial Regex Phone();

    [GeneratedRegex(@"\[(Person|Firma|Ort|E-Mail|Telefon|IBAN) (\d+)\]")]
    private static partial Regex Placeholder();

    /// <summary>Replaces names and identifiers. Longer names first, so "Jonas Weber" wins over "Jonas".</summary>
    public string Mask(string text, IEnumerable<ProtectedName> names)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);
        var masked = Mail().Replace(text, m => PlaceholderFor("E-Mail", m.Value));
        masked = Iban().Replace(masked, m => PlaceholderFor("IBAN", m.Value));
        masked = Phone().Replace(masked, m => PlaceholderFor("Telefon", m.Value));
        foreach (var name in names.Where(n => n.Name.Length is >= 2 and <= 80).OrderByDescending(n => n.Name.Length))
        {
            // Word borders that know umlauts; genitive s and hyphenated words stay readable ("Carlottas", "KGSt-Angebot").
            var pattern = @"(?<![\p{L}\p{N}])" + Regex.Escape(name.Name) + @"(?=s?(?![\p{L}\p{N}]))";
            masked = Regex.Replace(masked, pattern, _ => PlaceholderFor(Label(name.Kind), name.Name), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }

        return masked;
    }

    /// <summary>Puts the originals back, also deep inside objects and lists of the JSON answer.</summary>
    public JsonNode? Restore(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(Restore(text)),
        JsonArray array => new JsonArray([.. array.Select(Restore)]),
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, Restore(p.Value)))),
        null => null,
        _ => node.DeepClone(),
    };

    public string Restore(string text) => originals.Count == 0 ? text : Placeholder().Replace(text, m => originals.GetValueOrDefault(m.Value, m.Value));

    private string PlaceholderFor(string label, string original)
    {
        if (placeholders.TryGetValue(original, out var known))
        {
            return known;
        }

        var number = counters.GetValueOrDefault(label) + 1;
        counters[label] = number;
        var placeholder = string.Create(CultureInfo.InvariantCulture, $"[{label} {number}]");
        originals[placeholder] = original;
        placeholders[original] = placeholder;
        return placeholder;
    }

    private static string Label(NameKind kind) => kind switch
    {
        NameKind.Company => "Firma",
        NameKind.Place => "Ort",
        _ => "Person",
    };
}
