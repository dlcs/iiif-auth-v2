using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace IIIFAuth2.Core.Data;

/// <summary>
/// Helpers for configuring db context
/// </summary>
public static class AuthServicesContextConfiguration
{
    private const string ConnectionStringKey = "Postgres";
    private const string RunMigrationsKey = "RunMigrations";

    /// <summary>
    /// Register and configure <see cref="AuthServicesContext"/> 
    /// </summary>
    public static IServiceCollection AddAuthServicesContext(this IServiceCollection services,
        IConfiguration configuration)
        => services
            .AddDbContext<AuthServicesContext>(options =>
                SetupOptions(configuration, options));

    /// <summary>
    /// Add <see cref="AuthServicesContext"/> health check
    /// </summary>
    public static IServiceCollection AddAuthServicesHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks().AddDbContextCheck<AuthServicesContext>();
        return services;
    }

    /// <summary>
    /// Run EF migrations if "RunMigrations" = true
    /// </summary>
    public static IApplicationBuilder TryRunMigrations(this IApplicationBuilder applicationBuilder,
        IConfiguration configuration, ILogger logger)
    {
        if (!configuration.GetValue(RunMigrationsKey, false)) return applicationBuilder;

        using var context = new AuthServicesContext(GetOptionsBuilder(configuration).Options);

        var pendingMigrations = context.Database.GetPendingMigrations().ToList();
        if (pendingMigrations.Count == 0)
        {
            logger.LogInformation("No migrations to run");
            return applicationBuilder;
        }

        logger.LogInformation("Running migrations: {Migrations}", string.Join(",", pendingMigrations));
        context.Database.Migrate();

        return applicationBuilder;
    }

    private static DbContextOptionsBuilder<AuthServicesContext> GetOptionsBuilder(IConfiguration configuration)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AuthServicesContext>();
        SetupOptions(configuration, optionsBuilder);
        return optionsBuilder;
    }

    private static void SetupOptions(IConfiguration configuration,
        DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder
            .UseNpgsql(configuration.GetConnectionString(ConnectionStringKey), UseSingleQuery)
            .UseSnakeCaseNamingConvention();

    /// <summary>
    /// Load related collections in a single query. AccessService auto-includes 2 collections (RoleProviders and
    /// RoleProviderLinks), both from the same small join table, so splitting would only add round trips. Setting this
    /// explicitly also stops EF logging MultipleCollectionIncludeWarning for every such query
    /// </summary>
    public static void UseSingleQuery(NpgsqlDbContextOptionsBuilder npgsql)
        => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
}