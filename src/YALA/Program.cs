using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using YALA.Components;
using YALA.Components.Account;
using YALA.Data;
using YALA.Services;
using YALA.Client;
using YALA.Api;
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    // Keep the loopback defaults. Only the immediate TLS terminator supplies the scheme.
    var proxies = builder.Configuration["YALA_TRUSTED_PROXIES"] ?? "";
    foreach (var address in proxies.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (!System.Net.IPAddress.TryParse(address, out var ip))
            throw new InvalidOperationException("YALA_TRUSTED_PROXIES must contain comma-separated proxy IP addresses.");
        options.KnownProxies.Add(ip);
    }
});

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAntiforgery(options => options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUserContext>();
builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

var dataDirectory = Environment.GetEnvironmentVariable("YALA_DATA_DIR");
if (string.IsNullOrWhiteSpace(dataDirectory))
{
    var localDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    dataDirectory = string.IsNullOrWhiteSpace(localDataRoot)
        ? Path.Combine(builder.Environment.ContentRootPath, "Data")
        : Path.Combine(localDataRoot, "YALA");
}
dataDirectory = Path.GetFullPath(dataDirectory);
Directory.CreateDirectory(dataDirectory);
// Keep services that write files on the same resolved data root as the database
// and the image-serving endpoint, including during local development.
builder.Configuration["YALA_DATA_DIR"] = dataDirectory;

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? $"Data Source={Path.Combine(dataDirectory, "yala.db")};Cache=Shared";
connectionString = connectionString.Replace("{DataDirectory}", dataDirectory, StringComparison.OrdinalIgnoreCase);

Directory.CreateDirectory(Path.Combine(dataDirectory, "keys"));
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")))
    .SetApplicationName("YALA");

builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddScoped<HouseholdService>(sp => new HouseholdService(
    sp.GetRequiredService<CurrentUserContext>(),
    sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>()));
builder.Services.AddScoped<ShoppingListService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<StoreService>();
builder.Services.AddScoped<ImageService>();
builder.Services.AddScoped<ProductLookupService>();
builder.Services.AddScoped<UserAdministrationService>();
builder.Services.AddScoped<AccountDeletionService>();
builder.Services.AddSingleton<ShoppingListChangeNotifier>();
builder.Services.AddHttpClient("OpenFacts", client =>
{
    client.BaseAddress = new Uri("https://world.openfoodfacts.org/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("YALA/1.0 (https://github.com/GaryJS3/YALA)");
    client.Timeout = TimeSpan.FromSeconds(8);
});
builder.Services.AddHttpClient("UPCitemdb", client =>
{
    client.BaseAddress = new Uri("https://api.upcitemdb.com/");
    client.Timeout = TimeSpan.FromSeconds(8);
});
builder.Services.AddHttpClient("ProductImages", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("YALA/1.0 (https://github.com/GaryJS3/YALA)");
});

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;
        options.Password.RequiredLength = 8;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequireUppercase = false;
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(UserAdministrationService.AdministratorPolicy, policy =>
        policy.Requirements.Add(new AdministratorRequirement()));
});
builder.Services.AddScoped<IAuthorizationHandler, AdministratorAuthorizationHandler>();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
}

app.UseForwardedHeaders();
var httpsHost = app.Configuration["YALA_HTTPS_HOST"]?.Trim();
if (!string.IsNullOrEmpty(httpsHost))
{
    if (Uri.CheckHostName(httpsHost) != UriHostNameType.Dns)
        throw new InvalidOperationException("YALA_HTTPS_HOST must be a DNS hostname without a scheme, path, or port.");

    app.UseHsts();
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        // Keep the container's local HTTP probe independent of the public proxy.
        if (!request.IsHttps && !(request.Path == "/health" && request.Host.Host == "127.0.0.1"))
        {
            var target = Microsoft.AspNetCore.Http.Extensions.UriHelper.BuildAbsolute(
                "https", new HostString(httpsHost), request.PathBase, request.Path, request.QueryString);
            context.Response.Redirect(target, permanent: false, preserveMethod: true);
            return;
        }
        await next(context);
    });
}
app.UseAuthentication();
app.UseAuthorization();

// Local accounts have no email transport. Do not expose template confirmation
// links or accept requests that would silently send mail to a no-op sender.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (path.StartsWithSegments("/Account/RegisterConfirmation") ||
        path.StartsWithSegments("/Account/ResendEmailConfirmation") ||
        path.StartsWithSegments("/Account/ForgotPassword") ||
        path.StartsWithSegments("/Account/ForgotPasswordConfirmation") ||
        path.StartsWithSegments("/Account/Manage/Email"))
    {
        context.Response.Redirect(context.User.Identity?.IsAuthenticated == true ? "/Account/Manage" : "/Account/Login");
        return;
    }
    await next(context);
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api"), branch =>
    branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
app.UseAntiforgery();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/images"))
        context.Response.Headers.CacheControl = "no-store";
    await next(context);
});

app.MapStaticAssets();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "YALA" })).AllowAnonymous();
app.MapGet("/api/version", () =>
{
    var assembly = typeof(YalaApiEndpoints).Assembly;
    var version = assembly.GetName().Version?.ToString(3) ?? "unknown";
    var build = Program.BuildId;
    var timestamp = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "BuildTimestampUtc")?.Value;
    var label = $"v{version} · build {build} · {timestamp ?? "unknown build time"}";
    return Results.Ok(new { Version = version, Build = build, BuildTimestampUtc = timestamp, Label = label });
}).AllowAnonymous();
app.MapYalaApi();
app.MapGet("/blazor.web.js", (IWebHostEnvironment environment) =>
{
    var path = Path.Combine(environment.WebRootPath, "_framework", "blazor.web.js");
    return File.Exists(path)
        ? Results.File(path, "text/javascript")
        : Results.NotFound();
}).AllowAnonymous();
app.MapGet("/images/households/{householdId:guid}/{kind}/{fileName}", async (
    Guid householdId,
    string kind,
    string fileName,
    ClaimsPrincipal user,
    IDbContextFactory<ApplicationDbContext> dbFactory,
    CancellationToken cancellationToken) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
    if (userId is null || kind is not ("items" or "variants" or "stores") || string.IsNullOrWhiteSpace(fileName) || fileName != Path.GetFileName(fileName))
    {
        return Results.NotFound();
    }

    await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
    var isMember = await db.HouseholdMembers.AnyAsync(x => x.UserId == userId && x.HouseholdId == householdId && !x.Household.IsArchived, cancellationToken);
    if (!isMember) return Results.NotFound();

    var imageDirectory = Path.Combine(dataDirectory, "images", "households", householdId.ToString("D"), kind);
    var path = Path.GetFullPath(Path.Combine(imageDirectory, fileName));
    if (!path.StartsWith(Path.GetFullPath(imageDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        return Results.NotFound();

    var contentType = Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => null
    };
    if (contentType is null) return Results.NotFound();
    return Results.File(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), contentType, enableRangeProcessing: true);
}).RequireAuthorization();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(YALA.Client._Imports).Assembly);

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();

app.Run();

public partial class Program
{
    public static string BuildId { get; } = typeof(Program).Assembly.ManifestModule.ModuleVersionId.ToString("N")[..8];
}
