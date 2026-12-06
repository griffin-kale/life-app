using Life.Web.Auth;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(SecretFiles.Load(builder.Configuration["Life:SecretsDirectory"] ?? "/run/secrets"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<TodayRepository>();
builder.Services.AddSingleton<BerlinClock>();
builder.Services.AddScoped<CspNonce>();
// Umlauts stay readable in the HTML. The encoder still escapes everything that could break out of text or attributes.
builder.Services.AddSingleton(System.Text.Encodings.Web.HtmlEncoder.Create(System.Text.Unicode.UnicodeRanges.All));
builder.Services.AddRazorPages();
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "__Host-life-csrf";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
    options.SuppressXFrameOptionsHeader = true;
});
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

var app = builder.Build();

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler("/error");
app.UseStaticFiles();
app.UseMiddleware<SessionMiddleware>();
app.UseRouting();
app.UseAntiforgery();
app.MapGet("/health", () => Results.Text("ok"));
app.MapRazorPages();

await app.RunAsync().ConfigureAwait(false);

/// <summary>Entry point, public so the tests can start the app as a whole.</summary>
public partial class Program
{
    protected Program()
    {
    }
}
