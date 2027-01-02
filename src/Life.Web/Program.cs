using Life.Web.Auth;
using Life.Web.Claude;
using Life.Web.Compass;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Projects;
using Life.Web.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;

// "healthcheck": the container asks itself, because the image has no shell, curl or wget.
if (args is ["healthcheck"])
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    try
    {
        using var answer = await http.GetAsync(new Uri("http://127.0.0.1:8080/health")).ConfigureAwait(false);
        return answer.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(SecretFiles.Load(builder.Configuration["Life:SecretsDirectory"] ?? "/run/secrets"));
var domain = builder.Configuration["Life:Domain"];
if (string.IsNullOrWhiteSpace(domain))
{
    throw new InvalidOperationException("Missing setting: Life:Domain");
}

builder.Services.AddSingleton(SiteAddress.Create(domain, builder.Environment.IsDevelopment(), builder.Configuration["Life:DevelopmentOrigin"]));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CeremonyStore>();
builder.Services.AddSingleton<RateLimiter>();
builder.Services.AddSingleton<SetupState>();
builder.Services.AddSingleton<PasskeyStore>();
builder.Services.AddSingleton<IUserStore<LifeUser>>(services => services.GetRequiredService<PasskeyStore>());
builder.Services.AddIdentityCore<LifeUser>();
builder.Services.AddScoped<IPasskeyHandler<LifeUser>, PasskeyHandler<LifeUser>>();
builder.Services.Configure<IdentityPasskeyOptions>(options =>
{
    options.ServerDomain = domain;
    options.UserVerificationRequirement = "required";
    options.ResidentKeyRequirement = "required";
});
builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<Life.Web.Settings.QuietStore>();
builder.Services.AddHttpClient<Life.Web.Mail.IMailSender, Life.Web.Mail.CloudflareMailSender>(client => client.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<MailLogin>();
builder.Services.AddSingleton<TotpLogin>();
builder.Services.AddSingleton<TodayRepository>();
builder.Services.AddSingleton<BerlinClock>();
builder.Services.AddSingleton<ItemRepository>();
builder.Services.AddSingleton<ItemSorter>();
builder.Services.AddSingleton<WebLinkReader>();
builder.Services.AddSingleton<ILinkReader>(services => services.GetRequiredService<WebLinkReader>());
builder.Services.AddSingleton<Life.Web.Body.IFoodLookup, Life.Web.Body.OpenFoodFactsLookup>();
builder.Services.AddSingleton<Life.Web.Body.BodyRepository>();
builder.Services.AddSingleton<Life.Web.Body.DayRepository>();
builder.Services.AddSingleton<Life.Web.Core.CoreRepository>();
builder.Services.AddSingleton<Life.Web.Core.SundayRepository>();
builder.Services.AddSingleton<PileSorter>();
builder.Services.AddSingleton<ProjectRepository>();
builder.Services.AddSingleton<Life.Web.Projects.ProjectSuggestions>();
builder.Services.AddSingleton<FocusRepository>();
builder.Services.AddSingleton<CompassRepository>();
builder.Services.AddSingleton<Life.Web.Seasons.SeasonRepository>();
builder.Services.AddSingleton<Life.Web.Seasons.ChallengeRepository>();
builder.Services.AddSingleton<Life.Web.Checkins.CheckinRepository>();
builder.Services.AddSingleton<Life.Web.Bearings.BearingRepository>();
builder.Services.AddSingleton<Life.Web.Bearings.RingRepository>();
builder.Services.AddSingleton<Life.Web.Bearings.MilestoneRepository>();
builder.Services.AddSingleton<ClaudeClient>();
builder.Services.AddSingleton<Life.Web.Vault.VaultRepository>();
builder.Services.AddSingleton<Life.Web.Week.WeekRepository>();
builder.Services.AddSingleton<Life.Web.Calendar.ICloudCalDav>();
builder.Services.AddSingleton<Life.Web.Calendar.ICalDav>(services => services.GetRequiredService<Life.Web.Calendar.ICloudCalDav>());
builder.Services.AddSingleton<Life.Web.Calendar.CalendarRepository>();
builder.Services.AddHostedService<Life.Web.Calendar.CalendarSyncService>();
if (builder.Environment.IsDevelopment() && builder.Configuration["Life:TogetherFolder"] is { Length: > 0 } invented)
{
    builder.Services.AddSingleton<Life.Web.Together.ITogetherSources>(new Life.Web.Together.FolderTogetherSources(invented));
}
else
{
    builder.Services.AddSingleton<Life.Web.Together.ITogetherSources, Life.Web.Together.WebTogetherSources>();
}

builder.Services.AddSingleton<Life.Web.Together.TogetherBoard>();
builder.Services.AddHostedService<Life.Web.Together.TogetherService>();
builder.Services.AddSingleton<Life.Web.People.PeopleRepository>();
builder.Services.AddSingleton<Life.Web.Money.MoneyRepository>();
builder.Services.AddSingleton<Life.Web.Rest.RestRepository>();
builder.Services.AddSingleton<Life.Web.Whoop.WhoopHttpApi>();
builder.Services.AddSingleton<Life.Web.Whoop.IWhoopApi>(services => services.GetRequiredService<Life.Web.Whoop.WhoopHttpApi>());
builder.Services.AddSingleton<Life.Web.Whoop.WhoopRepository>();
builder.Services.AddHostedService<Life.Web.Whoop.WhoopSyncService>();
builder.Services.AddHttpClient<IClaudeTransport, AnthropicTransport>(client => client.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddHostedService<ItemSorterService>();
builder.Services.AddSingleton<Life.Web.Coach.CoachRepository>();
builder.Services.AddHostedService<Life.Web.Coach.CoachWriterService>();
builder.Services.AddSingleton<Life.Web.Push.WebPushSender>();
builder.Services.AddSingleton<Life.Web.Push.IPushSender>(services => services.GetRequiredService<Life.Web.Push.WebPushSender>());
builder.Services.AddSingleton<Life.Web.Push.PushRepository>();
builder.Services.AddSingleton<Life.Web.Settings.SettingsRepository>();
builder.Services.AddSingleton<Life.Web.Log.LogRepository>();
builder.Services.AddSingleton<Life.Web.Settings.FeedbackRepository>();
builder.Services.AddHostedService<Life.Web.Push.PushService>();
builder.Services.AddScoped<CspNonce>();
// Umlauts stay readable in the HTML. The encoder still escapes everything that could break out of text or attributes.
builder.Services.AddSingleton(System.Text.Encodings.Web.HtmlEncoder.Create(System.Text.Unicode.UnicodeRanges.All));
builder.Services.AddRouting(options => options.LowercaseUrls = true);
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
// Keys for cookies and form tokens live on their own volume, so a restart does not sign anyone out.
var keyDirectory = builder.Configuration["Life:KeyDirectory"];
if (!string.IsNullOrWhiteSpace(keyDirectory))
{
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keyDirectory)).SetApplicationName("life");
}

builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

// Caddy ends TLS and talks plain HTTP to the app. Only its network may say that the request came in over HTTPS.
var proxyNetwork = builder.Configuration["Life:ProxyNetwork"];
if (!string.IsNullOrWhiteSpace(proxyNetwork))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor;
        options.ForwardLimit = 1;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(proxyNetwork));
    });
}

var app = builder.Build();

if (!string.IsNullOrWhiteSpace(proxyNetwork))
{
    app.UseForwardedHeaders();
}

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler("/error");
app.UseStaticFiles();
app.UseMiddleware<SessionMiddleware>();
app.UseRouting();
app.UseAntiforgery();
app.MapGet("/health", () => Results.Text("ok"));
app.MapPasskeyEndpoints();
Life.Web.Vault.VaultEndpoints.MapVaultEndpoints(app);
Life.Web.Push.PushEndpoints.MapPushEndpoints(app);
Life.Web.Settings.SettingsEndpoints.MapSettingsEndpoints(app);
app.MapRazorPages();

await app.RunAsync().ConfigureAwait(false);
return 0;

/// <summary>Entry point, public so the tests can start the app as a whole.</summary>
public partial class Program
{
    protected Program()
    {
    }
}
