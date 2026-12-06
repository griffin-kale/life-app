using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Life.Web.Whoop;

public sealed record BodyDay(DateOnly Day, int? SleepMinutes, int? SleepPerformance, int? Recovery, decimal? Hrv, int? RestingHr, decimal? Strain);

public sealed record WhoopWorkout(string Id, DateOnly Day, string Kind, int Minutes, int Zone2Minutes, decimal? Strain, string? Sport);

public sealed record WhoopTokens(string Access, string Refresh, int ExpiresInSeconds);

/// <summary>
/// WHOOP through its official interface (OAuth 2, v2). Answers are foreign input: every value is checked for range and kind,
/// days are counted in Berlin, a nap is no night. Tokens are sealed with AES-GCM before they reach the database. Pure, without network.
/// </summary>
public static partial class WhoopRules
{
    public const string Host = "api.prod.whoop.com";
    public const string Scopes = "offline read:recovery read:cycles read:sleep read:workout read:body_measurement";
    public const int ShortSleepMinutes = 390;
    public const int GoodSleepMinutes = 420;
    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [GeneratedRegex("weight|strength|functional|powerlifting|crossfit|calisthenics", RegexOptions.IgnoreCase)]
    private static partial Regex StrengthSport();

    public static string AuthorizeUrl(string clientId, string redirectUri, string state)
        => $"https://{Host}/oauth/oauth2/auth?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope={Uri.EscapeDataString(Scopes)}&state={Uri.EscapeDataString(state)}";

    public static DateOnly BerlinDay(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Berlin).DateTime);

    /// <summary>Reads the token answer. Null when a token is missing; the lifetime falls back to one hour.</summary>
    public static WhoopTokens? Tokens(JsonObject? answer)
    {
        var access = Text(answer?["access_token"]);
        var refresh = Text(answer?["refresh_token"]);
        if (access is not { Length: > 0 } || refresh is not { Length: > 0 } || access.Length > 4000 || refresh.Length > 4000)
        {
            return null;
        }

        var expires = Number(answer?["expires_in"]) is { } seconds && seconds is > 0 and < 86400 * 30 ? (int)seconds : 3600;
        return new WhoopTokens(access, refresh, expires);
    }

    /// <summary>
    /// One row per Berlin day: the longest scored night (time in bed minus time awake) with its performance,
    /// the recovery of that night's sleep, and the strain of the cycle that started that day.
    /// </summary>
    public static IReadOnlyList<BodyDay> Days(IEnumerable<JsonObject> sleeps, IEnumerable<JsonObject> recoveries, IEnumerable<JsonObject> cycles)
    {
        ArgumentNullException.ThrowIfNull(sleeps);
        ArgumentNullException.ThrowIfNull(recoveries);
        ArgumentNullException.ThrowIfNull(cycles);
        var days = new Dictionary<DateOnly, BodyDay>();
        BodyDay At(DateOnly day) => days.TryGetValue(day, out var found) ? found : days[day] = new BodyDay(day, null, null, null, null, null, null);
        var nightOfSleep = new Dictionary<string, DateOnly>(StringComparer.Ordinal);

        foreach (var sleep in sleeps)
        {
            if (sleep["nap"] is JsonValue nap && nap.GetValueKind() == System.Text.Json.JsonValueKind.True || Text(sleep["score_state"]) != "SCORED" || Time(sleep["end"]) is not { } end)
            {
                continue;
            }

            var day = BerlinDay(end);
            if (Text(sleep["id"]) is { } id)
            {
                nightOfSleep[id] = day;
            }

            var stages = sleep["score"]?["stage_summary"];
            var minutes = Number(stages?["total_in_bed_time_milli"]) is { } bed ? (int)Math.Round((bed - (Number(stages?["total_awake_time_milli"]) ?? 0)) / 60000) : (int?)null;
            if (minutes is not (>= 0 and <= 1440))
            {
                continue;
            }

            var current = At(day);
            if ((current.SleepMinutes ?? -1) < minutes)
            {
                days[day] = current with { SleepMinutes = minutes, SleepPerformance = Whole(sleep["score"]?["sleep_performance_percentage"], 0, 100) };
            }
        }

        foreach (var recovery in recoveries)
        {
            if (Text(recovery["score_state"]) != "SCORED")
            {
                continue;
            }

            var day = Text(recovery["sleep_id"]) is { } id && nightOfSleep.TryGetValue(id, out var night) ? night : Time(recovery["created_at"]) is { } created ? BerlinDay(created) : (DateOnly?)null;
            if (day is not { } found)
            {
                continue;
            }

            var score = recovery["score"];
            days[found] = At(found) with
            {
                Recovery = Whole(score?["recovery_score"], 0, 100),
                Hrv = Number(score?["hrv_rmssd_milli"]) is { } hrv && hrv is >= 0 and <= 500 ? Math.Round(hrv, 1) : null,
                RestingHr = Whole(score?["resting_heart_rate"], 20, 250),
            };
        }

        foreach (var cycle in cycles)
        {
            if (Time(cycle["start"]) is { } start && Number(cycle["score"]?["strain"]) is { } strain && strain is >= 0 and <= 21)
            {
                var day = BerlinDay(start);
                days[day] = At(day) with { Strain = Math.Round(strain, 1) };
            }
        }

        return [.. days.Values.OrderBy(d => d.Day)];
    }

    /// <summary>A workout is intervals with 12 minutes in zones four and five, strength by its sport, zone 2 with 20 minutes in zones two and three.</summary>
    public static IReadOnlyList<WhoopWorkout> Workouts(IEnumerable<JsonObject> workouts)
    {
        ArgumentNullException.ThrowIfNull(workouts);
        var result = new List<WhoopWorkout>();
        foreach (var workout in workouts)
        {
            var state = Text(workout["score_state"]);
            if (state is not null && state != "SCORED" || Text(workout["id"]) is not { Length: > 0 and <= 100 } id || Time(workout["start"]) is not { } start || Time(workout["end"]) is not { } end || end <= start)
            {
                continue;
            }

            var zones = workout["score"]?["zone_durations"];
            int Zone(string key) => Number(zones?[key]) is { } ms && ms >= 0 ? (int)Math.Round(ms / 60000) : 0;
            var zone2 = Zone("zone_two_milli");
            var hard = Zone("zone_four_milli") + Zone("zone_five_milli");
            var sport = Life.Web.Projects.ProjectRules.Clean(Text(workout["sport_name"]), 60);
            var kind = hard >= 12 ? "intervals" : StrengthSport().IsMatch(sport) ? "strength" : zone2 + Zone("zone_three_milli") >= 20 ? "zone2" : "other";
            var minutes = (int)Math.Clamp(Math.Round((end - start).TotalMinutes), 1, 600);
            result.Add(new WhoopWorkout(id, BerlinDay(start), kind, minutes, Math.Min(zone2, 600), Number(workout["score"]?["strain"]) is { } s && s is >= 0 and <= 21 ? Math.Round(s, 1) : null, sport.Length > 0 ? sport : null));
        }

        return result;
    }

    public static decimal? Weight(JsonObject? body) => Number(body?["weight_kilogram"]) is { } kg && kg is > 30 and < 250 ? Math.Round(kg, 1) : null;

    /// <summary>Three nights in a row under six and a half hours, newest first.</summary>
    public static string? SleepWarning(IReadOnlyList<int?> lastNights)
    {
        ArgumentNullException.ThrowIfNull(lastNights);
        return lastNights.Count >= 3 && lastNights.Take(3).All(n => n is < ShortSleepMinutes) ? "Drei Nächte unter 6,5 Stunden. Heute kein hartes Training, früh ins Bett." : null;
    }

    public static string Hours(int minutes) => string.Create(CultureInfo.GetCultureInfo("de-DE"), $"{minutes / 60} h {minutes % 60:00} min");

    /// <summary>Seals a token: AES-256-GCM, key from the token key file, the person's id bound in, a fresh nonce each time.</summary>
    public static byte[] Seal(string tokenKey, Guid userId, string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        using var aes = new AesGcm(Key(tokenKey), 16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(token);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        aes.Encrypt(nonce, plain, cipher, tag, userId.ToByteArray());
        return [.. nonce, .. tag, .. cipher];
    }

    /// <summary>Opens a sealed token. Throws when the box was changed, belongs to someone else or the key is another one.</summary>
    public static string Open(string tokenKey, Guid userId, byte[] box)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (box.Length < 28)
        {
            throw new CryptographicException("Token box too short.");
        }

        using var aes = new AesGcm(Key(tokenKey), 16);
        var plain = new byte[box.Length - 28];
        aes.Decrypt(box.AsSpan(0, 12), box.AsSpan(28), box.AsSpan(12, 16), plain, userId.ToByteArray());
        return Encoding.UTF8.GetString(plain);
    }

    private static byte[] Key(string tokenKey) => SHA256.HashData(Encoding.UTF8.GetBytes("life-whoop-tokens:" + tokenKey));

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static DateTimeOffset? Time(JsonNode? node)
        => Text(node) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    private static decimal? Number(JsonNode? node)
        => node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number && decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static int? Whole(JsonNode? node, int min, int max) => Number(node) is { } n && n >= min && n <= max ? (int)Math.Round(n) : null;
}
