using Life.Web.Auth;
using Life.Web.Settings;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// Settings: appearance, sign-in and devices, names Claude never sees, links to notifications and the coach's notes, export.
/// Everything is a plain form except adding a passkey, which the browser's passkey API needs.
/// </summary>
public sealed class SettingsModel(SettingsRepository settings, FeedbackRepository feedback, QuietStore quiet) : PageModel
{
    public const string ThemeCookie = "__Host-life-theme";

    public static readonly IReadOnlyList<(string Code, string Name)> Themes = [("system", "Wie das Gerät"), ("light", "Hell"), ("dark", "Dunkel")];

    /// <summary>The theme a cookie stands for. Without a valid cookie Life follows the device.</summary>
    public static string ThemeOf(string? cookie) => cookie is "light" or "dark" ? cookie : "system";

    public IReadOnlyList<PasskeyRow> Passkeys { get; private set; } = [];

    public IReadOnlyList<NameRow> Names { get; private set; } = [];

    public bool Confirmed { get; private set; }

    public IReadOnlyList<FeedbackEntry> Feedback { get; private set; } = [];

    public string Theme { get; private set; } = "system";

    public string? Message { get; private set; }

    [BindProperty(SupportsGet = true, Name = "done")]
    public string? Done { get; set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        Passkeys = await settings.PasskeysAsync(UserId, cancellationToken).ConfigureAwait(false);
        Names = await settings.NamesAsync(UserId, cancellationToken).ConfigureAwait(false);
        Confirmed = await settings.IsConfirmedAsync(SettingsEndpoints.SessionHash(HttpContext), cancellationToken).ConfigureAwait(false);
        Feedback = await feedback.RecentAsync(UserId, cancellationToken).ConfigureAwait(false);
        Theme = ThemeOf(Request.Cookies[ThemeCookie]);
        Message ??= Done switch
        {
            "passkey" => "Der neue Passkey ist angemeldet.",
            "removed" => "Der Passkey ist entfernt.",
            "feedback" => "Danke. Die Meldung ist eingegangen.",
            _ => null,
        };
    }

    /// <summary>The theme belongs to the device: a cookie, no database.</summary>
    public IActionResult OnPostTheme(string? theme)
    {
        if (theme is "light" or "dark" or "system")
        {
            Response.Cookies.Append(ThemeCookie, theme, new CookieOptions { Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(365), IsEssential = true });
        }
        else
        {
            Response.Cookies.Delete(ThemeCookie, new CookieOptions { Secure = true, Path = "/" });
        }

        return Redirect("/settings");
    }

    public async Task<IActionResult> OnPostQuietAsync([FromForm(Name = "quiet")] string? value, CancellationToken cancellationToken)
    {
        if (value is "on" or "off")
        {
            await quiet.SetAsync(UserId, value == "on", cancellationToken).ConfigureAwait(false);
        }

        return Redirect("/settings");
    }

    public async Task<IActionResult> OnPostRemovePasskeyAsync(string? id, CancellationToken cancellationToken)
    {
        Message = await settings.RemovePasskeyAsync(UserId, SettingsEndpoints.SessionHash(HttpContext), id, cancellationToken).ConfigureAwait(false);
        if (Message is null)
        {
            return Redirect("/settings?done=removed#devices");
        }

        await OnGetAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostAddNameAsync(string? name, string? kind, CancellationToken cancellationToken)
    {
        Message = await settings.AddNameAsync(UserId, name, kind, cancellationToken).ConfigureAwait(false);
        if (Message is null)
        {
            return Redirect("/settings#names");
        }

        await OnGetAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostRemoveNameAsync(Guid id, CancellationToken cancellationToken)
    {
        await settings.RemoveNameAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return Redirect("/settings#names");
    }

    public async Task<IActionResult> OnPostEndAllAsync(CancellationToken cancellationToken)
    {
        await settings.EndAllSessionsAsync(UserId, cancellationToken).ConfigureAwait(false);
        Response.Cookies.Delete(SessionStore.CookieName, SessionStore.CookieOptions);
        return RedirectToPage("/Login");
    }

    public async Task<IActionResult> OnPostFeedbackAsync(string? kind, string? area, string? weight, string? text, CancellationToken cancellationToken)
    {
        Message = await feedback.AddAsync(UserId, kind, area, weight, text, cancellationToken).ConfigureAwait(false);
        if (Message is null)
        {
            return Redirect("/settings?done=feedback#feedback");
        }

        await OnGetAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostExportAsync(CancellationToken cancellationToken)
    {
        var file = await settings.ExportAsync(UserId, cancellationToken).ConfigureAwait(false);
        Response.Headers.CacheControl = "no-store";
        return File(file, "application/json", $"life-export-{DateTime.UtcNow:yyyy-MM-dd}.json");
    }
}
