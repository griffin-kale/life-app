using Life.Web.Auth;
using Life.Web.Push;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Notifications: turn them on for a device (needs script), choose which ones and when (plain form), send a test.</summary>
public sealed class NotificationsModel(PushRepository push) : PageModel
{
    public static readonly IReadOnlyList<(string Field, string Label)> Kinds =
    [
        ("morning", "Morgen-Check-in"), ("evening", "Abend-Check-in"), ("warning", "Warnsignale, höchstens eins am Tag"),
        ("afternoon", "Nachmittag um 15 Uhr, wenn von Heute noch nichts erledigt ist"), ("weekstart", "Wochenstart am Montag um 8:30"),
    ];

    /// <summary>With "Ruhig" on: one in the morning, one at noon, one in the evening.</summary>
    public static readonly IReadOnlyList<(string Field, string Label)> CoreKinds = [("morning", "Morgens: Heute"), ("sport", "Mittags: Sport"), ("evening", "Abends: Abendroutine")];

    public bool Available => push.Available;

    public string? PublicKey => push.PublicKey;

    public int Devices { get; private set; }

    public PushSettings Settings { get; private set; } = PushSettings.Default;

    public string? Message { get; private set; }

    [BindProperty(SupportsGet = true, Name = "on")]
    public string? On { get; set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public bool IsOn(string field) => field switch
    {
        "morning" => Settings.Morning,
        "evening" => Settings.Evening,
        "warning" => Settings.Warning,
        "afternoon" => Settings.Afternoon,
        "sport" => Settings.Sport,
        _ => Settings.WeekStart,
    };

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Devices = await push.CountAsync(UserId, cancellationToken).ConfigureAwait(false);
        Settings = await push.SettingsAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (On == "1")
        {
            Message = "Mitteilungen sind auf diesem Gerät an.";
        }
    }

    public async Task<IActionResult> OnPostSaveAsync(string[]? kinds, string? morningAt, string? eveningAt, string? sportAt, CancellationToken cancellationToken)
    {
        var chosen = (kinds ?? []).ToHashSet(StringComparer.Ordinal);
        if (PushRules.Minutes(morningAt) is not { } morning || PushRules.Minutes(eveningAt) is not { } evening)
        {
            Message = "Trag Uhrzeiten wie 07:00 ein.";
            await OnGetAsync(cancellationToken).ConfigureAwait(false);
            return Page();
        }

        var current = await push.SettingsAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (Navigation.IsQuiet(HttpContext))
        {
            if (PushRules.Minutes(sportAt) is not { } sport || sport <= morning || sport >= evening || evening < Life.Web.Core.CoreRules.EarliestEvening)
            {
                Message = "Erst morgens, dann Sport, dann abends. Der Abend beginnt frühestens um 17:00.";
                await OnGetAsync(cancellationToken).ConfigureAwait(false);
                return Page();
            }

            // The other kinds are not on this form and keep their setting for the day "Ruhig" goes off.
            await push.SaveSettingsAsync(UserId, current with { Morning = chosen.Contains("morning"), Sport = chosen.Contains("sport"), Evening = chosen.Contains("evening"), MorningAt = morning, SportAt = sport, EveningAt = evening }, cancellationToken).ConfigureAwait(false);
            return Redirect("/notifications");
        }

        await push.SaveSettingsAsync(UserId, new PushSettings(chosen.Contains("morning"), chosen.Contains("evening"), chosen.Contains("warning"), chosen.Contains("afternoon"), chosen.Contains("weekstart"), morning, evening, current.Sport, current.SportAt), cancellationToken).ConfigureAwait(false);
        return Redirect("/notifications");
    }

    public async Task<IActionResult> OnPostTestAsync(CancellationToken cancellationToken)
    {
        var sent = await push.SendAsync(UserId, new PushMessage("Life", "Probe: So sehen Mitteilungen von Life aus.", "/notifications", "test"), cancellationToken).ConfigureAwait(false);
        Message = sent > 0 ? "Die Probe ist unterwegs." : "Kein Gerät hat die Probe angenommen.";
        await OnGetAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }
}
