using IIIF.Presentation.V3.Strings;
using System.Diagnostics.CodeAnalysis;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace IIIFAuth2.Tests.Common;

/// <summary>
/// Xunit fixture that manages lifecycle for Postgres 18 container with migrations applied.
/// </summary>
public class DatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer  postgresContainer;

    public AuthServicesContext DbContext { get; private set; } = null!;
    public string ConnectionString { get; private set; } = null!;
    
    public const int Customer = 99;
    public const string CookieDomain = "localhost";
    public const string ClickthroughService = "clickthrough";
    public const string OidcService = "oidc";
    public Guid ClickthroughAccessId;
    public Guid ClickthroughRoleProviderId; 
    public Guid OidcAccessId;
    public Guid OidcRoleProviderId; 
    public const string ClickthroughRoleUri = "http://dlcs.test/99/clickthrough";
    public const string OidcRoleUri = "http://dlcs.test/99/oidc";
    public const string IpRestrictionService = "reading-room";
    public Guid IpRestrictionAccessId;
    public Guid IpRestrictionRoleProviderId;
    public const string IpRestrictionRoleUri = "http://dlcs.test/99/ip:reading-room";
    public const string IpRestrictionLocationPhrase = "in the Research Centre";
    public static readonly string[] IpRestrictionRanges = ["10.0.0.0/24", "2001:db8:1007::/48"];
    public const string AppointmentService = "appointment";
    public Guid AppointmentAccessId;
    public Guid AppointmentRoleProviderId;
    public const string AppointmentRoleUri = "http://dlcs.test/99/appointment:token-based";
    public const string AppointmentGestureTitle = "Use your appointment key";
    public const string AppointmentGestureMessage = "Enter the key from your appointment confirmation";
    /// <summary>Offers both the oidc and appointment role-providers, so renders a choice page</summary>
    public const string CombinedService = "sign-in";
    public const string CombinedServiceLabel = "Sign in or enter an appointment key";
    public Guid CombinedAccessId;
    /// <summary>Requires both the oidc and appointment role-providers, so renders steps</summary>
    public const string AllRequiredService = "sign-in-and-key";
    public Guid AllRequiredAccessId;

    public DatabaseFixture()
    {
        var postgresBuilder = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("db")
            .WithUsername("postgres")
            .WithPassword("postgtes_pword")
            .WithCleanUp(true)
            .WithLabel("iiifauth2_test", "True");
        
        postgresContainer = postgresBuilder.Build();
    }
    
    public async Task InitializeAsync()
    {
        // Start DB + apply migrations
        try
        {
            await postgresContainer.StartAsync();
            SetPropertiesFromContainer();
            await DbContext.Database.MigrateAsync();
            SeedData();
        }
        catch (Exception ex)
        {
            // ReSharper disable once UnusedVariable
            var m = ex.Message;
            throw;
        }
    }

    [SuppressMessage("Security", "EF1002:Risk of vulnerability to SQL injection.")]
    public void CleanUp()
    {
        DbContext.Database.ExecuteSqlRaw("DELETE FROM session_appointments;");
        DbContext.Database.ExecuteSqlRaw("DELETE FROM appointments;");
        DbContext.Database.ExecuteSqlRaw("DELETE FROM session_users;");
        DbContext.Database.ExecuteSqlRaw($"DELETE FROM roles WHERE role_provider_id not in ('{ClickthroughRoleProviderId.ToString()}', '{OidcRoleProviderId.ToString()}', '{IpRestrictionRoleProviderId.ToString()}', '{AppointmentRoleProviderId.ToString()}');");
        DbContext.Database.ExecuteSqlRaw($"DELETE FROM access_services WHERE id not in ('{ClickthroughAccessId.ToString()}', '{OidcAccessId.ToString()}', '{IpRestrictionAccessId.ToString()}', '{AppointmentAccessId.ToString()}', '{CombinedAccessId.ToString()}', '{AllRequiredAccessId.ToString()}');");
        DbContext.Database.ExecuteSqlRaw($"DELETE FROM role_providers WHERE id not in ('{ClickthroughRoleProviderId.ToString()}', '{OidcRoleProviderId.ToString()}', '{IpRestrictionRoleProviderId.ToString()}', '{AppointmentRoleProviderId.ToString()}');");
        DbContext.Database.ExecuteSqlRaw($"DELETE FROM customer_cookie_domains WHERE customer != '{Customer}';");
    }

    private void SeedData()
    {
        var clickthroughRoleProvider = new RoleProvider
        {
            Customer = Customer,
            Name = ClickthroughService,
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new ClickthroughConfiguration
                {
                    Config = RoleProviderType.Clickthrough, GestureMessage = "Test-Message", GestureTitle = "Test-Title"
                }
            }
        };
        var oidcRoleProvider = new RoleProvider
        {
            Customer = Customer,
            Name = OidcService,
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new OidcConfiguration
                {
                    Config = RoleProviderType.Oidc, GestureMessage = "Test-Message", GestureTitle = "Test-Title",
                    Provider = "auth0", Domain = "http://sample-domain.idp", Scopes = "test-scope",
                    ClientId = "clientId", ClientSecret = "secretsmanager:clientSecret",
                    UnknownValueBehaviour = UnknownMappingValueBehaviour.Fallback,
                    FallbackMapping = new[] { "OidcRoleUri" }
                }
            }
        };
        var ipRestrictionRoleProvider = new RoleProvider
        {
            Customer = Customer,
            Name = IpRestrictionService,
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new IpRestrictionConfiguration
                {
                    Config = RoleProviderType.IpRestriction, Ranges = IpRestrictionRanges,
                    LocationPhrase = IpRestrictionLocationPhrase
                }
            }
        };
        var appointmentRoleProvider = new RoleProvider
        {
            Customer = Customer,
            Name = AppointmentService,
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new AppointmentConfiguration
                {
                    Config = RoleProviderType.Appointment, GestureTitle = AppointmentGestureTitle,
                    GestureMessage = AppointmentGestureMessage
                }
            }
        };
        DbContext.RoleProviders.AddRange(clickthroughRoleProvider, oidcRoleProvider, ipRestrictionRoleProvider,
            appointmentRoleProvider);
        
        var clickthroughAccessService = new AccessService
        {
            Customer = Customer,
            Id = ClickthroughAccessId,
            Name = ClickthroughService,
            Profile = AccessServiceProfiles.Active,
            RoleProviders = [clickthroughRoleProvider]
        };
        var oidcAccessService = new AccessService
        {
            Customer = Customer,
            Id = OidcAccessId,
            Name = OidcService,
            Profile = AccessServiceProfiles.Active,
            RoleProviders = [oidcRoleProvider]
        };
        var ipRestrictionAccessService = new AccessService
        {
            Customer = Customer,
            Id = IpRestrictionAccessId,
            Name = IpRestrictionService,
            Profile = AccessServiceProfiles.External,
            RoleProviders = [ipRestrictionRoleProvider]
        };
        var appointmentAccessService = new AccessService
        {
            Customer = Customer,
            Id = AppointmentAccessId,
            Name = AppointmentService,
            Profile = AccessServiceProfiles.Active,
            RoleProviders = [appointmentRoleProvider]
        };
        var combinedAccessService = new AccessService
        {
            Customer = Customer,
            Id = CombinedAccessId,
            Name = CombinedService,
            Profile = AccessServiceProfiles.Active,
            Label = new LanguageMap("en", CombinedServiceLabel),
            RoleProviders = [oidcRoleProvider, appointmentRoleProvider]
        };
        var allRequiredAccessService = new AccessService
        {
            Customer = Customer,
            Id = AllRequiredAccessId,
            Name = AllRequiredService,
            Profile = AccessServiceProfiles.Active,
            RequireAll = true,
            RoleProviders = [oidcRoleProvider, appointmentRoleProvider]
        };
        DbContext.AccessServices.AddRange(clickthroughAccessService, oidcAccessService, ipRestrictionAccessService,
            appointmentAccessService, combinedAccessService, allRequiredAccessService);

        DbContext.Roles.AddRange(new Role
        {
            Customer = Customer,
            Id = ClickthroughRoleUri,
            Name = "clickthrough-role",
            RoleProviderId = clickthroughRoleProvider.Id
        }, new Role
        {
            Customer = Customer,
            Id = OidcRoleUri,
            Name = "oid-role",
            RoleProviderId = oidcRoleProvider.Id
        }, new Role
        {
            Customer = Customer,
            Id = IpRestrictionRoleUri,
            Name = "ip-role",
            RoleProviderId = ipRestrictionRoleProvider.Id
        }, new Role
        {
            Customer = Customer,
            Id = AppointmentRoleUri,
            Name = "appointment-role",
            RoleProviderId = appointmentRoleProvider.Id
        });
        ClickthroughAccessId = clickthroughAccessService.Id;
        ClickthroughRoleProviderId = clickthroughRoleProvider.Id;
        OidcAccessId = oidcAccessService.Id;
        OidcRoleProviderId = oidcRoleProvider.Id;
        IpRestrictionAccessId = ipRestrictionAccessService.Id;
        IpRestrictionRoleProviderId = ipRestrictionRoleProvider.Id;
        AppointmentAccessId = appointmentAccessService.Id;
        CombinedAccessId = combinedAccessService.Id;
        AllRequiredAccessId = allRequiredAccessService.Id;
        AppointmentRoleProviderId = appointmentRoleProvider.Id;

        DbContext.CustomerCookieDomains.Add(new CustomerCookieDomain
        {
            Customer = Customer,
            Domains = new List<string> { CookieDomain }
        });
        DbContext.SaveChanges();
    }

    public Task DisposeAsync() => postgresContainer.StopAsync();

    public AuthServicesContext CreateNewAuthServiceContext()
        => new(
            new DbContextOptionsBuilder<AuthServicesContext>()
                .UseNpgsql(ConnectionString)
                .UseSnakeCaseNamingConvention()
                .Options
        );
    
    private void SetPropertiesFromContainer()
    {
        ConnectionString = postgresContainer.GetConnectionString();

        // Create new context using connection string for Postgres container
        DbContext = CreateNewAuthServiceContext();
    }
}
