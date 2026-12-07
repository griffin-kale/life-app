using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Life.Web.Projects;

namespace Life.Web.Body;

/// <summary>Per 100 grams, from Open Food Facts. Only the number of the barcode ever leaves the server.</summary>
public sealed record Food(string Ean, string Name, string? Brand, decimal? Kcal, decimal? Protein, decimal? Carbs, decimal? Fat, decimal? PortionGrams);

/// <summary>Claude's estimate of a meal: ranges, because a sentence or a photo never gives exact grams.</summary>
public sealed record MealEstimate(string Name, decimal Protein, decimal ProteinTo, decimal Kcal, decimal KcalTo, bool Vegetables);

/// <summary>Food in Life: meals by sentence or by barcode number, protein against a goal from body weight. Pure, without a database.</summary>
public static partial class FoodRules
{
    public const decimal ProteinPerKilo = 1.6m;
    public const decimal DefaultWeight = 80;
    public const int MaxMealText = 600;

    public static readonly IReadOnlyList<(string Code, string Name)> Meals = [("breakfast", "Frühstück"), ("lunch", "Mittag"), ("dinner", "Abend"), ("snack", "Snack")];

    [GeneratedRegex(@"^(\d{8}|\d{12,14})$")]
    private static partial Regex EanPattern();

    public static bool IsEan(string? ean) => ean is not null && EanPattern().IsMatch(ean);

    public static string MealOrDefault(string? meal) => Meals.Any(m => m.Code == meal) ? meal! : "snack";

    public static string MealName(string code) => Meals.FirstOrDefault(m => m.Code == code).Name ?? code;

    /// <summary>A sensible meal for the hour, so the person rarely has to choose.</summary>
    public static string MealFor(int minuteOfDay) => minuteOfDay switch
    {
        < 11 * 60 => "breakfast",
        < 15 * 60 => "lunch",
        >= 17 * 60 and < 22 * 60 => "dinner",
        _ => "snack",
    };

    /// <summary>1.6 grams of protein per kilo; without a weight Life counts with 80 kilos.</summary>
    public static int ProteinGoal(decimal? weightKg) => (int)Math.Round((weightKg ?? DefaultWeight) * ProteinPerKilo, MidpointRounding.AwayFromZero);

    public static decimal? Weight(string? input)
        => decimal.TryParse((input ?? "").Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var kg) && kg is >= 30 and <= 250 ? Math.Round(kg, 1) : null;

    public static decimal? Grams(string? input)
        => decimal.TryParse((input ?? "").Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var grams) && grams is > 0 and <= 3000 ? Math.Round(grams, 0) : null;

    /// <summary>Scales the values per 100 grams to the eaten amount. Missing values stay missing.</summary>
    public static (decimal? Kcal, decimal? Protein, decimal? Carbs, decimal? Fat) Portion(Food food, decimal grams)
    {
        ArgumentNullException.ThrowIfNull(food);
        decimal? Scale(decimal? per100) => per100 is { } value ? Math.Round(value * grams / 100, 1) : null;
        return (Scale(food.Kcal), Scale(food.Protein), Scale(food.Carbs), Scale(food.Fat));
    }

    /// <summary>Reads an answer of Open Food Facts. Unknown, nameless or absurd values count as nothing found.</summary>
    public static Food? CheckProduct(string ean, JsonObject? answer)
    {
        if (!IsEan(ean) || answer?["product"] is not JsonObject product || answer["status"] is JsonValue status && status.ToJsonString() == "0")
        {
            return null;
        }

        var german = ProjectRules.Clean(Text(product["product_name_de"]), 160);
        var name = german.Length > 0 ? german : ProjectRules.Clean(Text(product["product_name"]), 160);
        if (name.Length == 0)
        {
            return null;
        }

        var brand = ProjectRules.Clean(Text(product["brands"])?.Split(',')[0], 80);
        var nutriments = product["nutriments"] as JsonObject;
        return new Food(ean, name, brand.Length > 0 ? brand : null,
            Number(nutriments?["energy-kcal_100g"], 1000), Number(nutriments?["proteins_100g"], 100), Number(nutriments?["carbohydrates_100g"], 100), Number(nutriments?["fat_100g"], 100),
            Number(product["serving_quantity"], 2000));
    }

    public static string EstimatePrompt(string meal) => string.Join("\n\n",
        "ESSEN",
        "Schätze die Nährwerte dieser Mahlzeit für eine Person. Sei ehrlich mit der Unsicherheit: gib Spannen, keine Scheingenauigkeit. Nennt der Text Grammangaben, rechne damit genau.",
        "Mahlzeit (oft diktiert):\n" + ProjectRules.Clean(meal, MaxMealText),
        "Antworte nur mit JSON: {\"name\": string (höchstens 6 Wörter, deutsch), \"protein_from\": Zahl in g, \"protein_to\": Zahl in g, \"kcal_from\": Zahl, \"kcal_to\": Zahl, \"vegetables\": true oder false (Gemüse oder Salat dabei)}");

    /// <summary>Claude's estimate is unsafe input: numbers within sense, the upper end never below the lower, a short name without markup.</summary>
    public static MealEstimate CheckEstimate(JsonObject? answer, string fallbackName)
    {
        var proteinFrom = Number(answer?["protein_from"], 300) ?? 0;
        var proteinTo = Math.Max(proteinFrom, Number(answer?["protein_to"], 300) ?? proteinFrom);
        var kcalFrom = Number(answer?["kcal_from"], 5000) ?? 0;
        var kcalTo = Math.Max(kcalFrom, Number(answer?["kcal_to"], 5000) ?? kcalFrom);
        var name = ProjectRules.Clean(Text(answer?["name"]), 80);
        if (name.Length < 2 || name.IndexOfAny(['<', '>', '{', '}', '[', ']']) >= 0)
        {
            name = ProjectRules.Clean(fallbackName, 40);
        }

        return new MealEstimate(name, proteinFrom, proteinTo, kcalFrom, kcalTo, answer?["vegetables"] is JsonValue veg && veg.GetValueKind() == System.Text.Json.JsonValueKind.True);
    }

    /// <summary>"80 g" or "70–90 g".</summary>
    public static string Range(decimal from, decimal to, string unit)
    {
        var german = CultureInfo.GetCultureInfo("de-DE");
        var low = Math.Round(from, 0).ToString("0", german);
        var high = Math.Round(to, 0).ToString("0", german);
        return low == high ? $"{low} {unit}" : $"{low}–{high} {unit}";
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static decimal? Number(JsonNode? node, decimal max)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        var raw = value.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.Number => value.ToJsonString(),
            System.Text.Json.JsonValueKind.String => value.GetValue<string>(),
            _ => null,
        };
        return decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number >= 0 && number <= max ? Math.Round(number, 1) : null;
    }
}
