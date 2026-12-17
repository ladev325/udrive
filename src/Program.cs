using System.Threading.RateLimiting;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Util.Store;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using MongoDB.Driver;

// env
DotNetEnv.Env.Load();
string googleClientId = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID") ??
                        throw new InvalidOperationException("GOOGLE_CLIENT_ID is missing");
string googleClientSecret = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET") ??
                            throw new InvalidOperationException("GOOGLE_CLIENT_SECRET is missing");

if (args.FirstOrDefault() == "google-auth")
{
    var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
        new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = googleClientId, ClientSecret = googleClientSecret },
            Prompt = "consent",
        },
        GoogleDriveStore.Scopes, "udrive", CancellationToken.None, new NullDataStore());
    Console.WriteLine($"GOOGLE_REFRESH_TOKEN={credential.Token.RefreshToken}");
    return;
}

string googleRefreshToken = Environment.GetEnvironmentVariable("GOOGLE_REFRESH_TOKEN") ??
                            throw new InvalidOperationException("GOOGLE_REFRESH_TOKEN is missing");
string mongoConnectionString = Environment.GetEnvironmentVariable("MONGODB_CONNECTION_STRING") ??
                               throw new InvalidOperationException("MONGODB_CONNECTION_STRING is missing");
string mongoDatabase = Environment.GetEnvironmentVariable("MONGODB_DATABASE") ??
                       throw new InvalidOperationException("MONGODB_DATABASE is missing");

string tokenExpirationDaysStr = Environment.GetEnvironmentVariable("TOKEN_EXPIRATION_DAYS") ??
                                throw new InvalidOperationException("TOKEN_EXPIRATION_DAYS is missing");
string hostUrl = Environment.GetEnvironmentVariable("HOST_URL") ??
                 throw new InvalidOperationException("HOST_URL is missing");
if (!int.TryParse(tokenExpirationDaysStr, out int tokenExpirationDays))
    throw new InvalidOperationException("TOKEN_EXPIRATION_DAYS is not a valid integer");

// optional limits (defaults: 2 GB per user incl. trash and vault, 500 MB per file)
long MegabytesEnv(string name, long fallback) =>
    long.TryParse(Environment.GetEnvironmentVariable(name), out var mb) && mb > 0 ? mb * 1024 * 1024 : fallback * 1024 * 1024;
var limits = new DriveLimits(
    QuotaBytes: MegabytesEnv("USER_QUOTA_MB", 2048),
    MaxFileBytes: MegabytesEnv("MAX_FILE_MB", 500),
    TrashLifetime: TimeSpan.FromDays(30));


// services
var builder = WebApplication.CreateBuilder(args);
// uploads are raw bodies of one file; a little headroom for the vault's encryption overhead
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = limits.MaxFileBytes + 1024 * 1024);

builder.Services.AddSingleton<IMongoClient>(new MongoClient(mongoConnectionString));
builder.Services.AddSingleton(sp => new MongoDb(sp.GetRequiredService<IMongoClient>().GetDatabase(mongoDatabase)));
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<UserManager>();

builder.Services.AddSingleton(sp => new GoogleDriveStore(googleClientId, googleClientSecret, googleRefreshToken,
    sp.GetRequiredService<ILogger<GoogleDriveStore>>()));
builder.Services.AddSingleton(limits);
builder.Services.AddScoped<DriveService>();
builder.Services.AddScoped<NotesService>();
builder.Services.AddHostedService<TrashCleanup>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "udrive.session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.Cookie.SameSite = SameSiteMode.Lax; // blocks cross-site POST/PATCH/DELETE from carrying the cookie
        o.ExpireTimeSpan = TimeSpan.FromDays(tokenExpirationDays);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    });
builder.Services.AddAuthorization();

// Brute-force protection for login/signup: 10 attempts per minute per IP.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.OnRejected = async (ctx, token) =>
        await ctx.HttpContext.Response.WriteAsJsonAsync(new { error = "TOO_MANY_ATTEMPTS" }, token);
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
await app.Services.GetRequiredService<MongoDb>().CreateIndexes();
await app.Services.GetRequiredService<GoogleDriveStore>().InitAsync();

app.UseDefaultFiles(); // serves wwwroot/index.html (the built frontend) at "/"
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapAuthEndpoints();
app.MapDriveEndpoints();
app.MapVaultEndpoints();
app.MapNotesEndpoints();

// Unknown /api routes are real 404s; everything else is the single-page frontend.
app.Map("/api/{**rest}", () => Results.NotFound());
app.MapFallbackToFile("index.html");

app.Run(hostUrl);