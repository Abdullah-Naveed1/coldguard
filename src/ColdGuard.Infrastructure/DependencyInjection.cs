using ColdGuard.Application;
using ColdGuard.Application.Abstractions;
using ColdGuard.Infrastructure.Data;
using ColdGuard.Infrastructure.Repositories;
using ColdGuard.Infrastructure.Weather;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ColdGuard.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers every infrastructure implementation behind its application interface.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        // snake_case columns -> PascalCase properties
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        var connectionString = config.GetConnectionString("ColdGuard")
            ?? throw new InvalidOperationException("ConnectionStrings:ColdGuard is not configured. See README.");
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(connectionString).Build());

        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.Configure<SeedOptions>(config.GetSection(SeedOptions.Section));

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddSingleton<IDistributedLock, PostgresAdvisoryLock>();
        services.AddSingleton<MigrationRunner>();
        services.AddSingleton<Seeder>();

        // One DbSession per request / per background cycle, shared by every repository in that scope.
        services.AddScoped<DbSession>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<DbSession>());
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRegionRepository, RegionRepository>();
        services.AddScoped<ILocationRepository, LocationRepository>();
        services.AddScoped<IRoomRepository, RoomRepository>();
        services.AddScoped<IRequirementRepository, RequirementRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IStockRepository, StockRepository>();
        services.AddScoped<IWeatherRepository, WeatherRepository>();
        services.AddScoped<IAlertRuleRepository, AlertRuleRepository>();
        services.AddScoped<IAlertRepository, AlertRepository>();
        services.AddScoped<IWebhookRepository, WebhookRepository>();

        // Weather provider: chosen by configuration, same interface either way.
        services.AddSingleton<ProviderCircuitBreaker>();
        services.AddSingleton<SimulatorState>();
        var provider = config.GetSection(WeatherOptions.Section)["Provider"] ?? "OpenMeteo";
        if (provider.Equals("Simulated", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<IWeatherProvider, SimulatedWeatherProvider>();
        }
        else
        {
            services.AddTransient<ResilienceHandler>();
            services.AddHttpClient<IWeatherProvider, OpenMeteoWeatherProvider>((sp, http) =>
                {
                    var o = sp.GetRequiredService<IOptions<WeatherOptions>>().Value;
                    http.BaseAddress = new Uri(o.OpenMeteoBaseUrl);
                    // The resilience handler applies its own per-attempt timeout; this is the outer limit.
                    http.Timeout = TimeSpan.FromSeconds(o.RequestTimeoutSeconds * (o.MaxRetries + 2) + 30);
                })
                .AddHttpMessageHandler<ResilienceHandler>();
        }

        services.AddHttpClient<IWebhookSender, HttpWebhookSender>((sp, http) =>
            http.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<WebhookOptions>>().Value.TimeoutSeconds));

        return services;
    }
}
