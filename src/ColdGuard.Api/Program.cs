using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ColdGuard.Api;
using ColdGuard.Application;
using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Services;
using ColdGuard.Infrastructure;
using ColdGuard.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---------- Options ----------
builder.Services.Configure<WeatherOptions>(config.GetSection(WeatherOptions.Section));
builder.Services.Configure<AlertingOptions>(config.GetSection(AlertingOptions.Section));
builder.Services.Configure<WebhookOptions>(config.GetSection(WebhookOptions.Section));

// ---------- Layers ----------
builder.Services.AddInfrastructure(config);

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<IAccessScopeProvider, AccessScopeProvider>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<LocationService>();
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<RoomService>();
builder.Services.AddScoped<StockService>();
builder.Services.AddScoped<AlertRuleService>();
builder.Services.AddScoped<AlertService>();
builder.Services.AddScoped<AlertEvaluationService>();
builder.Services.AddScoped<WeatherCycleRunner>();
builder.Services.AddScoped<WeatherQueryService>();
builder.Services.AddScoped<WebhookService>();
builder.Services.AddScoped<WebhookDispatchService>();

builder.Services.AddHostedService<WeatherIngestionWorker>();
builder.Services.AddHostedService<WebhookDispatchWorker>();

// ---------- Security ----------
var jwt = config.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
if (Encoding.UTF8.GetByteCount(jwt.SigningKey) < 32)
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes. Set it with an environment variable (Jwt__SigningKey).");
    // Development convenience: a random key per process. Tokens stop working when the app restarts.
    jwt.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    builder.Services.PostConfigure<JwtOptions>(o => o.SigningKey = jwt.SigningKey);
    Console.WriteLine("WARNING: Jwt:SigningKey not set; using a random development key. Tokens will not survive a restart.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;   // keep claim names exactly as issued ("sub", "region"…)
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RoleClaimType = System.Security.Claims.ClaimTypes.Role,
            NameClaimType = "unique_name"
        };
    });
builder.Services.AddAuthorization(Policies.Configure);

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

// ---------- HTTP ----------
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<ProblemExceptionHandler>();

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database")
    .AddCheck<WeatherFeedHealthCheck>("weather-feed");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ColdGuard - cold storage & weather alerts API",
        Version = "v1",
        Description = "1. POST /api/auth/login  2. Click Authorize and paste the accessToken  3. Call anything else. " +
                      "All times are UTC (ISO 8601, 'Z'); fields ending in 'Local' show the location's wall-clock time."
    });
    var scheme = new OpenApiSecurityScheme
    {
        Name = "Authorization", Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", In = ParameterLocation.Header,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
    };
    o.AddSecurityDefinition("Bearer", scheme);
    o.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = Array.Empty<string>() });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
});

var app = builder.Build();

// ---------- Database: create/upgrade schema, seed on first run ----------
if (config.GetValue("Database:MigrateOnStartup", true))
{
    await app.Services.GetRequiredService<MigrationRunner>().MigrateAsync();
    await app.Services.GetRequiredService<Seeder>().SeedAsync();
}

// ---------- Pipeline ----------
// Order matters: errors are caught around everything; auth runs before the rate limiter and controllers.
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSwagger();
app.UseSwaggerUI(o =>
{
    o.SwaggerEndpoint("/swagger/v1/swagger.json", "ColdGuard v1");
    o.DocumentTitle = "ColdGuard API";
    o.EnablePersistAuthorization();
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous().ExcludeFromDescription();
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResultStatusCodes = { [HealthStatus.Degraded] = StatusCodes.Status200OK },
    ResponseWriter = async (ctx, report) =>
    {
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString(), e.Value.Description, e.Value.Data })
        });
    }
}).AllowAnonymous();
app.MapControllers();

app.Run();

/// <summary>Exposed for integration tests (WebApplicationFactory).</summary>
public partial class Program;
