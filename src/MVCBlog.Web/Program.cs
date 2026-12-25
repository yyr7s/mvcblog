using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Net.Http.Headers;
using MVCBlog.Business;
using MVCBlog.Business.Caching;
using MVCBlog.Business.Commands;
using MVCBlog.Business.Email;
using MVCBlog.Business.IO;
using MVCBlog.Data;
using MVCBlog.Web.Infrastructure;
using MVCBlog.Web.Infrastructure.Caching;
using MVCBlog.Web.Infrastructure.Mvc;
using MVCBlog.Web.Infrastructure.Mvc.Health;
using MVCBlog.Web.Infrastructure.Security;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog();

// Add builder.Services to the container.
builder.Services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo("DataEncrpytionKeys"));

builder.Services.Configure<BlogSettings>(builder.Configuration.GetSection("BlogSettings"));
builder.Services.Configure<MailSettings>(builder.Configuration.GetSection("MailSettings"));

// Redis cache when ConnectionStrings:Redis is configured, in-memory cache otherwise.
builder.Services.AddBlogCaching(builder.Configuration);

builder.Services.Configure<CookiePolicyOptions>(options =>
{
    // This lambda determines whether user consent for non-essential cookies is needed for a given request.
    options.CheckConsentNeeded = context => true;
    options.MinimumSameSitePolicy = Microsoft.AspNetCore.Http.SameSiteMode.None;
});

builder.Services.AddDbContext<EFUnitOfWork>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("EFUnitOfWork")));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddDefaultIdentity<User>(config =>
{
    // Lockout settings
    config.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(30);
    config.Lockout.MaxFailedAccessAttempts = 10;

    // User settings
    // TOOD: Enable if desired: config.SignIn.RequireConfirmedEmail = true;
    config.User.RequireUniqueEmail = true;
})
    .AddDefaultUI()
    .AddEntityFrameworkStores<EFUnitOfWork>()
    .AddErrorDescriber<LocalizedIdentityErrorDescriber>();

// JWT bearer authentication for the Web API. The Identity cookie scheme stays the
// default for the MVC pages, so API clients must authenticate with a bearer token.
var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
bool usingEphemeralJwtKey = string.IsNullOrWhiteSpace(jwtOptions.Key);
if (usingEphemeralJwtKey)
{
    // Never ship a hard-coded signing key: without configuration a random key is
    // generated, which is fine for a single local instance but invalidates tokens on restart.
    jwtOptions.Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
}

if (Encoding.UTF8.GetByteCount(jwtOptions.Key) < 32)
{
    throw new InvalidOperationException("Jwt:Key must be at least 32 bytes long.");
}

builder.Services.Configure<JwtOptions>(options =>
{
    options.Issuer = jwtOptions.Issuer;
    options.Audience = jwtOptions.Audience;
    options.Key = jwtOptions.Key;
    options.ExpiresMinutes = jwtOptions.ExpiresMinutes;
});
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddAuthentication()
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key)),
            ClockSkew = TimeSpan.FromSeconds(30),
        };

        // Authentication failures of the API are answered with ProblemDetails as well.
        options.Events = new JwtBearerEvents
        {
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await Results.Problem(
                    title: "Unauthorized",
                    detail: "A valid bearer token is required to access this resource.",
                    statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context.HttpContext);
            },
            OnForbidden = async context =>
            {
                await Results.Problem(
                    title: "Forbidden",
                    detail: "The access token does not grant access to this resource.",
                    statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context.HttpContext);
            },
        };
    });

builder.Services.AddLocalization();

builder.Services.AddControllersWithViews()
    .AddViewLocalization(options => options.ResourcesPath = "Resources");

builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

builder.Services.AddTransient<INotificationService, EmailNotificationService>();
builder.Services.AddTransient<IEmailSender, EmailSenderAdapter>();
builder.Services.AddTransient<IImageFileProvider, ImageFileProvider>();
builder.Services.AddTransient<IBlogEntryFileFileProvider, BlogEntryFileFileProvider>();

// Add CommandHandlers with decoractor
// See https://github.com/khellang/Scrutor
foreach (var serviceType in typeof(ICommandHandler<>).Assembly.GetTypes())
{
    // Open generic types (e.g. decorators) are not concrete handlers and must not be registered here.
    if (serviceType.IsAbstract || serviceType.IsInterface || serviceType.BaseType == null || serviceType.ContainsGenericParameters)
    {
        continue;
    }

    foreach (var interfaceType in serviceType.GetInterfaces())
    {
        if (interfaceType.IsGenericType && typeof(ICommandHandler<>).IsAssignableFrom(interfaceType.GetGenericTypeDefinition()))
        {
            // Register service
            builder.Services.AddScoped(interfaceType, serviceType);

            break;
        }
    }
}

builder.Services.Decorate(typeof(ICommandHandler<>), typeof(CommandLoggingDecorator<>));

// Content-changing commands invalidate the blog cache after a successful write.
// High-frequency counter commands (visits, file downloads) are deliberately not decorated.
Type[] cacheInvalidatingCommands =
[
    typeof(AddOrUpdateBlogEntryCommand),
    typeof(DeleteBlogEntryCommand),
    typeof(AddBlogEntryCommentCommand),
    typeof(DeleteBlogEntryCommentCommand),
    typeof(AddOrUpdateBlogEntryFileCommand),
    typeof(DeleteBlogEntryFileCommand),
];

foreach (var commandType in cacheInvalidatingCommands)
{
    builder.Services.Decorate(
        typeof(ICommandHandler<>).MakeGenericType(commandType),
        typeof(CacheInvalidatingCommandHandlerDecorator<>).MakeGenericType(commandType));
}

builder.Services.AddHealthChecks()
    .AddSqlServer(builder.Configuration["ConnectionStrings:EFUnitOfWork"]!)
    .AddCheck<LogfileHealthCheck>("Log files");

var app = builder.Build();

if (usingEphemeralJwtKey)
{
    app.Logger.LogWarning(
        "Jwt:Key is not configured; an ephemeral signing key was generated. Issued API tokens become invalid when the application restarts.");
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        const int durationInSeconds = 24 * 60 * 60; // 24 hours
        ctx.Context.Response.Headers[HeaderNames.CacheControl] = "public,max-age=" + durationInSeconds;
    }
});
app.UseCookiePolicy();

var policies = new HeaderPolicyCollection()
    .AddDefaultSecurityHeaders().
    AddContentSecurityPolicy(builder =>
    {
        builder.AddDefaultSrc().None();
        builder.AddFrameSrc().From(["https://www.youtube-nocookie.com"]);
        builder.AddBaseUri().None();
        builder.AddManifestSrc().Self();
        builder.AddConnectSrc().Self();
        builder.AddFontSrc().Self();
        builder.AddObjectSrc().None();
        builder.AddFormAction().Self();
        builder.AddImgSrc().Self().From(["https://i2.wp.com", "https://www.gravatar.com"]);
        builder.AddScriptSrc().Self();
        builder.AddStyleSrc().Self().UnsafeInline();
        builder.AddMediaSrc().Self();
        builder.AddFrameAncestors().None();
    })
    .AddPermissionsPolicy(builder => builder.AddCamera().None())
    .AddReferrerPolicySameOrigin();

app.UseSecurityHeaders(policies);

var supportedCultures = new[]
{
    new CultureInfo("en"),
    new CultureInfo("de")
};

app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture(supportedCultures[0]),
    SupportedCultures = supportedCultures,
    SupportedUICultures = supportedCultures
});

app.UseStatusCodePagesWithReExecute("/Error/{0}");
app.UseRouting();

app.UseSerilogRequestLogging();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Blog}/{action=Index}/{id?}");
app.MapRazorPages();

app.UseHealthChecks("/health", new HealthCheckOptions()
{
    ResponseWriter = WriteResponse
});

var loggerConfiguration = new LoggerConfiguration()
       .MinimumLevel.Information()
       .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
       .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Query", Serilog.Events.LogEventLevel.Error)
       .Enrich.FromLogContext()
       .WriteTo.File("Logs/Log.txt", outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level}] [{SourceContext}] {Message}{NewLine}{Exception}", rollingInterval: RollingInterval.Day)
       .WriteTo.Logger(l => l.Filter.ByIncludingOnly(e => e.Level >= Serilog.Events.LogEventLevel.Error)
       .WriteTo.File("Logs/Errors/ErrorLog.txt", outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level}] [{SourceContext}] {Message}{NewLine}{Exception}", rollingInterval: RollingInterval.Day));

// Seq is optional: log events are only shipped when a server URL is configured.
var seqServerUrl = builder.Configuration["Seq:ServerUrl"];
if (!string.IsNullOrWhiteSpace(seqServerUrl))
{
    loggerConfiguration.WriteTo.Seq(seqServerUrl, apiKey: builder.Configuration["Seq:ApiKey"]);
}

Log.Logger = loggerConfiguration.CreateLogger();

using (var serviceScope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
{
    var context = serviceScope.ServiceProvider.GetService<EFUnitOfWork>();
    await context!.Database.MigrateAsync();
}

try
{
    Log.Information("Starting application");
    app.Run();
    Log.Information("Stopped application");
    return 0;
}
catch (Exception exception)
{
    Log.Fatal(exception, "Application terminated unexpectedly");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

static Task WriteResponse(HttpContext httpContext, HealthReport result)
{
    var writerOptions = new JsonWriterOptions
    {
        Indented = true
    };

    using (var ms = new MemoryStream())
    {
        using (var writer = new Utf8JsonWriter(ms, options: writerOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("status", result.Status.ToString());
            writer.WriteStartObject("results");

            foreach (var kv in result.Entries)
            {
                writer.WriteStartObject(kv.Key);
                writer.WriteString("status", kv.Value.Status.ToString());
                writer.WriteString("description", kv.Value.Description);

                writer.WriteStartObject("data");
                foreach (var item in kv.Value.Data)
                {
                    writer.WriteString(item.Key, item.Value?.ToString());
                }

                writer.WriteEndObject();

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        httpContext.Response.ContentType = "application/json";
        return httpContext.Response.WriteAsync(Encoding.UTF8.GetString(ms.ToArray()));
    }
}

/// <summary>
/// Exposes the entry point assembly to <c>WebApplicationFactory&lt;Program&gt;</c> in integration tests.
/// </summary>
public partial class Program
{
}
