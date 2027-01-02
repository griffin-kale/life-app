using System.Globalization;
using System.Text.Json;

namespace Life.Web.Together;

/// <summary>One hour of the forecast. Rain, condition and gusts describe the hour that ends at this moment, the temperature the moment itself.</summary>
public sealed record WeatherHour(DateTimeOffset At, double Temperature, double Rain, double Wind, double Gust, string Condition);

/// <summary>What the weather card says: the temperature, what to wear, what to watch for.</summary>
public sealed record WeatherLook(string Temperature, string Wear, string Note);

/// <summary>Reads the forecast and turns it into clothes, by fixed rules. Pure, without network and without Claude.</summary>
public static class WeatherRules
{
    /// <summary>The part of the day that counts for clothes.</summary>
    public const int DayStarts = 7;
    public const int DayEnds = 19;

    /// <summary>Less than this in an hour (mm) is not worth a word.</summary>
    public const double Wet = 0.2;

    /// <summary>Gusts in km/h from which the card warns. The weather service calls 62 and more a storm.</summary>
    public const double Storm = 62;

    /// <summary>The answer of Bright Sky in DWD units (°C, mm, km/h). An hour without temperature is left out.</summary>
    public static IReadOnlyList<WeatherHour> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var hours = new List<WeatherHour>();
        foreach (var row in document.RootElement.GetProperty("weather").EnumerateArray().Take(200))
        {
            if (Number(row, "temperature") is not { } temperature)
            {
                continue;
            }

            var wind = Number(row, "wind_speed") ?? 0;
            var condition = row.TryGetProperty("condition", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "";
            hours.Add(new WeatherHour(row.GetProperty("timestamp").GetDateTimeOffset(), temperature, Number(row, "precipitation") ?? 0, wind, Number(row, "wind_gust_speed") ?? wind, condition));
        }

        return hours;
    }

    /// <summary>The look at one day. On a running day only the hours still to come count. Null when the forecast has nothing for it.</summary>
    public static WeatherLook? Look(IReadOnlyList<WeatherHour> hours, DateOnly day, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hours);
        var opens = BerlinTime.At(day, DayStarts);
        var from = now > opens ? now : opens;
        var ahead = hours.Where(h => h.At > from && h.At <= BerlinTime.At(day, DayEnds)).OrderBy(h => h.At).ToList();
        if (ahead.Count == 0)
        {
            return null;
        }

        // Today the temperature outside now, for a coming day the one at eight in the morning.
        var moment = BerlinTime.Day(now) == day ? now : BerlinTime.At(day, 8);
        var shown = hours.MinBy(h => (h.At - moment).Duration())!;
        var wet = ahead.Where(h => h.Rain >= Wet).ToList();
        var snow = wet.Any(h => h.Condition is "snow" or "sleet");
        return new WeatherLook(Degrees(shown.Temperature), Wear(ahead.Min(Felt), ahead.Max(h => h.Temperature), wet.Count > 0, snow), Note(ahead, wet));
    }

    /// <summary>What to put on for the coldest hour, at most three pieces.</summary>
    public static string Wear(double coldest, double warmest, bool wet, bool snow)
        => (coldest, wet, snow) switch
        {
            (_, _, true) => "Schneehose, Mütze, Handschuhe",
            ( < 7, true, _) => "Matschhose, Winterjacke, Mütze",
            ( < 0, _, _) => "Winterjacke, Mütze, Handschuhe",
            ( < 7, _, _) => "Winterjacke, Mütze",
            ( < 13, true, _) => "Regenjacke, Pullover, Gummistiefel",
            ( < 13, _, _) => "Jacke, Pullover",
            (_, true, _) => "Regenjacke, Gummistiefel",
            _ when warmest >= 25 => "T-Shirt, Sonnenhut, Sonnencreme",
            ( < 18, _, _) => "Dünne Jacke",
            _ => "T-Shirt",
        };

    /// <summary>Wind chill after the usual formula: below 10 °C and from 5 km/h on, else the temperature itself.</summary>
    public static double Felt(WeatherHour hour)
    {
        ArgumentNullException.ThrowIfNull(hour);
        var (t, v) = (hour.Temperature, hour.Wind);
        return t > 10 || v < 5 ? t : 13.12 + 0.6215 * t + (0.3965 * t - 11.37) * Math.Pow(v, 0.16);
    }

    /// <summary>Like "−2°", never "−0°".</summary>
    public static string Degrees(double value)
    {
        var whole = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(whole < 0 ? "−" : "")}{Math.Abs(whole)}°");
    }

    private static string Note(List<WeatherHour> ahead, List<WeatherHour> wet)
    {
        string text;
        if (wet.Count == 0)
        {
            text = "Trocken, bis " + Degrees(ahead.Max(h => h.Temperature));
        }
        else
        {
            var first = wet[0];
            var kind = first.Condition switch { "snow" => "Schnee", "sleet" => "Schneeregen", "hail" => "Hagel", "thunderstorm" => "Gewitter", _ => "Regen" };
            // The amount belongs to the hour before its time stamp.
            text = first == ahead[0]
                ? wet[^1] == ahead[^1] ? kind + ", auch am Abend" : $"{kind} bis {BerlinTime.Hour(wet[^1].At)} Uhr"
                : $"{kind} ab {BerlinTime.Hour(first.At.AddHours(-1))} Uhr";
            if (ahead.Min(h => h.Temperature) <= 0 && wet.Any(h => h.Condition is not "snow"))
            {
                text += ", Glätte möglich";
            }
        }

        return ahead.Max(h => h.Gust) >= Storm ? text + ", Sturmböen" : text;
    }

    private static double? Number(JsonElement row, string name)
        => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
}

/// <summary>Berlin days and hours of a moment.</summary>
public static class BerlinTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public static DateTimeOffset At(DateOnly day, int hour)
    {
        var local = day.ToDateTime(new TimeOnly(hour, 0));
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }

    public static DateOnly Day(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Zone).DateTime);

    public static int Hour(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Zone).Hour;
}
