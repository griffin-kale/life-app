using Life.Web.Settings;

namespace Life.Web.Auth;

public sealed record CurrentUser(Guid Id);

/// <summary>
/// Every page needs a valid session. Without one the visitor goes to the fixed sign-in page.
/// There is no return parameter: targets after sign-in and sign-out are fixed in code.
/// </summary>
public sealed class SessionMiddleware(RequestDelegate next)
{
    private static readonly string[] Open = ["/login", "/login/options", "/login/finish", "/login/code", "/setup", "/setup/options", "/setup/finish", "/health", "/error", "/whoop/callback"];

    public async Task InvokeAsync(HttpContext context, SessionStore sessions, QuietStore quiet)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessions);

        var path = context.Request.Path.Value ?? "/";
        if (Open.Contains(path, StringComparer.Ordinal))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var userId = await sessions.ValidateAsync(context.Request.Cookies[SessionStore.CookieName], context.RequestAborted).ConfigureAwait(false);
        if (userId is null)
        {
            context.Response.Cookies.Delete(SessionStore.CookieName, new CookieOptions { Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/" });
            context.Response.Redirect("/login", permanent: false);
            return;
        }

        context.Features.Set(new CurrentUser(userId.Value));
        context.Features.Set(new Quiet(await quiet.IsOnAsync(userId.Value, context.RequestAborted).ConfigureAwait(false)));
        await next(context).ConfigureAwait(false);
    }
}
