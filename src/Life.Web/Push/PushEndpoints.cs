using System.Text.Json;
using Life.Web.Auth;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;

namespace Life.Web.Push;

/// <summary>push.js hands the browser's subscription over as JSON. Origin, content type and CSRF token are checked like every write.</summary>
public static class PushEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record Keys(string? P256dh, string? Auth);

    public sealed record SubscriptionRequest(string? Endpoint, Keys? Keys);

    public static void MapPushEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/push/subscribe", SubscribeAsync);
        app.MapPost("/push/unsubscribe", UnsubscribeAsync);
    }

    private static Guid UserId(HttpContext context) => context.Features.GetRequiredFeature<CurrentUser>().Id;

    private static async Task<SubscriptionRequest?> ReadAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site)
    {
        var raw = await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        try
        {
            return raw is null ? null : JsonSerializer.Deserialize<SubscriptionRequest>(raw, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<IResult> SubscribeAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, PushRepository push)
    {
        var body = await ReadAsync(context, antiforgery, site).ConfigureAwait(false);
        return body is not null && push.Available && await push.SubscribeAsync(UserId(context), body.Endpoint, body.Keys?.P256dh, body.Keys?.Auth, context.RequestAborted).ConfigureAwait(false)
            ? Results.Json(new { ok = true })
            : Results.BadRequest();
    }

    private static async Task<IResult> UnsubscribeAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, PushRepository push)
    {
        var body = await ReadAsync(context, antiforgery, site).ConfigureAwait(false);
        return body is null ? Results.BadRequest() : Results.Json(new { ok = await push.UnsubscribeAsync(UserId(context), body.Endpoint, context.RequestAborted).ConfigureAwait(false) });
    }
}
