using System.Net;
using IIIF;
using IIIF.Auth.V2;
using IIIF.Presentation.V3.Strings;
using IIIF.Serialisation;
using IIIFAuth2.API.Tests.TestingInfrastructure;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using IIIFAuth2.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace IIIFAuth2.API.Tests.Integration;

/// <summary>
/// Tests of presentation requests
/// </summary>
[Trait("Category", "Integration")]
[Collection(DatabaseCollection.CollectionName)]
public class ServicesTests : IClassFixture<AuthWebApplicationFactory>
{
    private readonly HttpClient httpClient;
    private readonly AuthServicesContext dbContext;
    private readonly string connectionString;

    public ServicesTests(AuthWebApplicationFactory factory, DatabaseFixture dbFixture)
    {
        dbContext = dbFixture.DbContext;
        connectionString = dbFixture.ConnectionString;
        httpClient = factory
            .WithConnectionString(dbFixture.ConnectionString)
            .CreateClient();

        dbFixture.CleanUp();
    }

    [Fact]
    public async Task GetServicesDescription_Returns400_IfNoRolesProvided()
    {
        // Arrange
        const string path = "services/12345";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
    
    [Fact]
    public async Task GetServicesDescription_Returns400_IfAssetIdInvalid()
    {
        // Arrange
        const string path = "services/12345?roles=hello";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
    
    [Fact]
    public async Task GetServicesDescription_Returns404_IfRoleExists_ButAssetIsDifferentCustomer()
    {
        // Arrange
        var path = $"services/1/2/asset?roles={DatabaseFixture.ClickthroughRoleUri}";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetServicesDescription_Returns404_IfRoleNotFound()
    {
        // Arrange
        const string path = "services/99/2/asset?roles=does-not-exist";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetServicesDescription_Returns404_IfRoleFound_ButNoAccessServiceOffersProvider()
    {
        // Arrange
        var roleProvider = new RoleProvider
        {
            Id = Guid.NewGuid(), Customer = DatabaseFixture.Customer, Name = "no-access-service",
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new ClickthroughConfiguration
                    { Config = RoleProviderType.Clickthrough }
            }
        };
        await dbContext.RoleProviders.AddAsync(roleProvider);
        await dbContext.Roles.AddAsync(new Role
        {
            RoleProviderId = roleProvider.Id, Customer = DatabaseFixture.Customer, Id = "no-access-service",
            Name = "test"
        });
        await dbContext.SaveChangesAsync();

        const string path = "services/99/2/asset?roles=no-access-service";
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetServicesDescription_ReturnsServicesDescription_IfRoleAndAccessServiceFound()
    {
        // Arrange
        var path = $"services/99/2/asset?roles={DatabaseFixture.ClickthroughRoleUri}";

        var expected = new AuthProbeService2
        {
            Id = "https://orchestrator.testing/auth/v2/probe/99/2/asset",
            Service = new List<IService>
            {
                new AuthAccessService2
                {
                    Id = "http://localhost/auth/v2/access/99/clickthrough",
                    Profile = "active",
                    Service = new List<IService>
                    {
                        new AuthAccessTokenService2 { Id = "http://localhost/auth/v2/access/99/token", },
                        new AuthLogoutService2
                        {
                            Id = "http://localhost/auth/v2/99/clickthrough/logout",
                            Label = new LanguageMap("en", $"Logout of {DatabaseFixture.ClickthroughService}")
                        }
                    }
                }
            }
        };
        
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        probeService.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetServicesDescription_ReturnsServicesDescription_ForAdjunct_IfRoleAndAccessServiceFound()
    {
        // Arrange
        var path = $"services/99/2/asset/adjunct-1?roles={DatabaseFixture.ClickthroughRoleUri}";

        var expected = new AuthProbeService2
        {
            Id = "https://orchestrator.testing/auth/v2/probe/99/2/asset/adjunct-1",
            Service = new List<IService>
            {
                new AuthAccessService2
                {
                    Id = "http://localhost/auth/v2/access/99/clickthrough",
                    Profile = "active",
                    Service = new List<IService>
                    {
                        new AuthAccessTokenService2 { Id = "http://localhost/auth/v2/access/99/token", },
                        new AuthLogoutService2
                        {
                            Id = "http://localhost/auth/v2/99/clickthrough/logout",
                            Label = new LanguageMap("en", $"Logout of {DatabaseFixture.ClickthroughService}")
                        }
                    }
                }
            }
        };

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        probeService.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetServicesDescription_Returns400_IfTooManyPathSegments()
    {
        // Arrange
        var path = $"services/99/2/asset/adjunct-1/extra?roles={DatabaseFixture.ClickthroughRoleUri}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetServicesDescription_ReturnsServicesDescription_SingleService_IfMultipleRoles_OneNotFound()
    {
        // Arrange
        var path = $"services/99/2/asset?roles={DatabaseFixture.ClickthroughRoleUri},role-not-found";

        var expected = new AuthProbeService2
        {
            Id = "https://orchestrator.testing/auth/v2/probe/99/2/asset",
            Service = new List<IService>
            {
                new AuthAccessService2
                {
                    Id = "http://localhost/auth/v2/access/99/clickthrough",
                    Profile = "active",
                    Service = new List<IService>
                    {
                        new AuthAccessTokenService2 { Id = "http://localhost/auth/v2/access/99/token", },
                        new AuthLogoutService2
                        {
                            Id = "http://localhost/auth/v2/99/clickthrough/logout",
                            Label = new LanguageMap("en", $"Logout of {DatabaseFixture.ClickthroughService}")
                        }
                    }
                }
            }
        };
        
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        probeService.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetServicesDescription_ReturnsExternalService_IfIpRole()
    {
        // Arrange
        var path = $"services/99/2/asset?roles={Uri.EscapeDataString(DatabaseFixture.IpRestrictionRoleUri)}";

        var expected = new AuthProbeService2
        {
            Id = "https://orchestrator.testing/auth/v2/probe/99/2/asset",
            Service = new List<IService>
            {
                new AuthAccessService2
                {
                    Id = $"http://localhost/auth/v2/access/99/{DatabaseFixture.IpRestrictionService}",
                    Profile = "external",
                    Label = new LanguageMap("en", "Available in the Research Centre"),
                    Service = new List<IService>
                    {
                        new AuthAccessTokenService2
                        {
                            Id = "http://localhost/auth/v2/access/99/token",
                            ErrorHeading = new LanguageMap("en", "Not available at your location"),
                            ErrorNote = new LanguageMap("en", "Only available in the Research Centre"),
                        },
                    }
                }
            }
        };

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        probeService.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetServicesDescription_ReturnsExternalServiceFirst_IfIpAndClickthroughRoles()
    {
        // Arrange
        var path =
            $"services/99/2/asset?roles={DatabaseFixture.ClickthroughRoleUri},{Uri.EscapeDataString(DatabaseFixture.IpRestrictionRoleUri)}";

        var expected = new AuthProbeService2
        {
            Id = "https://orchestrator.testing/auth/v2/probe/99/2/asset",
            Service = new List<IService>
            {
                new AuthAccessService2
                {
                    Id = $"http://localhost/auth/v2/access/99/{DatabaseFixture.IpRestrictionService}",
                    Profile = "external",
                    Label = new LanguageMap("en", "Available in the Research Centre"),
                    Service = new List<IService>
                    {
                        new AuthAccessTokenService2
                        {
                            Id = "http://localhost/auth/v2/access/99/token",
                            ErrorHeading = new LanguageMap("en", "Not available at your location"),
                            ErrorNote = new LanguageMap("en", "Only available in the Research Centre"),
                        },
                    }
                },
                new AuthAccessService2
                {
                    Id = "http://localhost/auth/v2/access/99/clickthrough",
                    Profile = "active",
                    Service = new List<IService>
                    {
                        new AuthAccessTokenService2 { Id = "http://localhost/auth/v2/access/99/token", },
                        new AuthLogoutService2
                        {
                            Id = "http://localhost/auth/v2/99/clickthrough/logout",
                            Label = new LanguageMap("en", $"Logout of {DatabaseFixture.ClickthroughService}")
                        }
                    }
                }
            }
        };

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        probeService.Should().BeEquivalentTo(expected, opts => opts.WithStrictOrdering());
    }

    [Theory]
    [InlineData("{ip}%2B{clickthrough}", new[] { "clickthrough" })]
    [InlineData("{ip}+{clickthrough}", new[] { "clickthrough" })] // unencoded + decodes to space, also AND
    [InlineData("{ip}%2Bunknown-role", new string[0])]
    [InlineData("{ip}%2B{clickthrough},{ip}", new[] { "{ipService}", "clickthrough" })]
    [InlineData("{clickthrough}%2B{oidc}", new[] { "clickthrough-and-oidc" })]
    public async Task GetServicesDescription_ExternalService_OnlyForEntriesOfIpRoles(string roles, string[] expected)
    {
        var path = "services/99/2/asset?roles=" + roles
            .Replace("{ip}", Uri.EscapeDataString(DatabaseFixture.IpRestrictionRoleUri))
            .Replace("{clickthrough}", DatabaseFixture.ClickthroughRoleUri)
            .Replace("{oidc}", DatabaseFixture.OidcRoleUri);

        var response = await httpClient.GetAsync(path);

        if (expected.Length == 0)
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            return;
        }
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        var expectedIds = expected.Select(e => "http://localhost/auth/v2/access/99/" + e
            .Replace("{ipService}", DatabaseFixture.IpRestrictionService)
            .Replace("{oidcService}", DatabaseFixture.OidcService)).ToList();
        var ids = probeService.Service!.Cast<AuthAccessService2>().Select(s => s.Id).ToList();
        ids.Should().BeEquivalentTo(expectedIds);
        if (expected[0] == "{ipService}") ids[0].Should().Be(expectedIds[0], "external service is first");
    }

    [Fact]
    public async Task GetServicesDescription_ExternalService_UsesGenericLabel_IfNoLabelOrLocationPhrase()
    {
        // Arrange
        // Customer specific to this test as customer records are cached
        const int customer = 98;
        const string role = "http://dlcs.test/98/ip:no-place-name";
        await AddIpRestriction(customer, role, locationPhrase: null, label: null);

        var path = $"services/{customer}/2/asset?roles={Uri.EscapeDataString(role)}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        var accessService = probeService.Service.Should().ContainSingle().Which.As<AuthAccessService2>();
        accessService.Label["en"].Should().ContainSingle(s => s == "Available at permitted locations");
        var tokenService = accessService.Service.Should().ContainSingle().Which.As<AuthAccessTokenService2>();
        tokenService.ErrorHeading["en"].Should().ContainSingle(s => s == "Not available at your location");
        tokenService.ErrorNote["en"].Should().ContainSingle(s => s == "Only available from permitted locations");
    }

    [Fact]
    public async Task GetServicesDescription_ExternalService_UsesGenericLabel_IfUseGenericLocationWording()
    {
        // Arrange
        var client = CreateGenericLocationWordingClient(connectionString);
        var path = $"services/99/2/asset?roles={Uri.EscapeDataString(DatabaseFixture.IpRestrictionRoleUri)}";

        // Act
        var response = await client.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        var accessService = probeService.Service.Should().ContainSingle().Which.As<AuthAccessService2>();
        accessService.Label["en"].Should().ContainSingle(s => s == "Available at permitted locations");
        var tokenService = accessService.Service.Should().ContainSingle().Which.As<AuthAccessTokenService2>();
        tokenService.ErrorNote["en"].Should().ContainSingle(s => s == "Only available from permitted locations",
            "generic wording applies to token service errors too");
    }

    [Fact]
    public async Task GetServicesDescription_ExternalService_UsesAccessServiceLabel_IfSet()
    {
        // Arrange
        // Customer specific to this test as customer records are cached
        const int customer = 97;
        const string role = "http://dlcs.test/97/ip:with-label";
        await AddIpRestriction(customer, role, locationPhrase: "in the Library",
            label: new LanguageMap("en", "On site access"));

        var path = $"services/{customer}/2/asset?roles={Uri.EscapeDataString(role)}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        var accessService = probeService.Service.Should().ContainSingle().Which.As<AuthAccessService2>();
        accessService.Label["en"].Should().ContainSingle(s => s == "On site access");
    }

    [Fact]
    public async Task GetServicesDescription_ExternalService_UsesConfiguredTokenErrors_IfSet()
    {
        // Arrange
        // Customer specific to this test as customer records are cached
        const int customer = 96;
        const string role = "http://dlcs.test/96/ip:with-errors";
        await AddIpRestriction(customer, role, locationPhrase: "in the Library", label: null,
            errorHeading: new LanguageMap("en", "Configured heading"),
            errorNote: new LanguageMap("en", "Configured note"));

        var path = $"services/{customer}/2/asset?roles={Uri.EscapeDataString(role)}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        var accessService = probeService.Service.Should().ContainSingle().Which.As<AuthAccessService2>();
        var tokenService = accessService.Service.Should().ContainSingle().Which.As<AuthAccessTokenService2>();
        tokenService.ErrorHeading["en"].Should().ContainSingle(s => s == "Configured heading");
        tokenService.ErrorNote["en"].Should().ContainSingle(s => s == "Configured note");
    }

    [Fact]
    public async Task GetServicesDescription_ExternalService_DefaultsTokenErrorHeading_IfOnlyNoteSet()
    {
        // Arrange
        // Customer specific to this test as customer records are cached
        const int customer = 95;
        const string role = "http://dlcs.test/95/ip:note-only";
        await AddIpRestriction(customer, role, locationPhrase: "in the Library", label: null,
            errorNote: new LanguageMap("en", "Configured note"));

        var path = $"services/{customer}/2/asset?roles={Uri.EscapeDataString(role)}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        var accessService = probeService.Service.Should().ContainSingle().Which.As<AuthAccessService2>();
        var tokenService = accessService.Service.Should().ContainSingle().Which.As<AuthAccessTokenService2>();
        tokenService.ErrorHeading["en"].Should().ContainSingle(s => s == "Not available at your location",
            "errorHeading must be present if errorNote is");
        tokenService.ErrorNote["en"].Should().ContainSingle(s => s == "Configured note");
    }

    [Theory]
    [InlineData(9311, "entra,appt", new[] { "entra", "appt" })]
    [InlineData(9312, "entra%2Bappt", new[] { "all" })]
    [InlineData(9313, "appt%2Bentra", new[] { "all" })]
    [InlineData(9314, "entra", new[] { "entra" })]
    [InlineData(9315, "entra,entra%2Bappt", new[] { "entra", "all" })]
    [InlineData(9316, "entra%2Bappt,okta", new[] { "all", "okta" })]
    [InlineData(9317, "ip:room%2Bappt", new[] { "appt" })]
    [InlineData(9318, "ip:room%2Bentra%2Bappt", new[] { "all" })]
    [InlineData(9319, "ip:room,appt", new[] { "on-site", "appt" })]
    [InlineData(9320, "click%2Bentra", new[] { "click-entra" })]
    [InlineData(9321, "click,entra", new[] { "entra", "click" })]
    [InlineData(9322, "ip:room%2Bip:hall,appt", new[] { "appt" })]
    [InlineData(9323, "ip:room%2Bip:hall,ip:hall", new[] { "hall" })]
    [InlineData(9324, "ip:room%2Bip:hall%2Bappt,entra", new[] { "entra" })]
    public async Task GetServicesDescription_ServicePerOrEntry_CombinedServicePerAndEntry(int customer, string roles,
        string[] expected)
    {
        // Customer per case as records are cached
        await AddProviderSet(customer, ("entra", ["entra"]), ("appt", ["appt"]), ("okta", ["okta"]),
            ("click", ["click"]), ("all", ["entra", "appt"]), ("click-entra", ["click", "entra"]),
            ("on-site", ["ip:room"]), ("hall", ["ip:hall"]));

        var ids = await GetServiceIds(customer, roles);

        ids.Should().Equal(expected.Select(e => ServiceId(customer, e)));
    }

    [Fact]
    public async Task GetServicesDescription_AndEntry_CreatesCombinedService_IfNoneOffersExactlyItsProviders()
    {
        const int customer = 9326;
        await AddProviderSet(customer, ("entra", ["entra"]), ("appt", ["appt"]),
            ("everything", ["entra", "appt", "okta"]));

        var ids = await GetServiceIds(customer, "entra%2Bappt");
        var again = await GetServiceIds(customer, "appt%2Bentra");

        ids.Should().Equal(ServiceId(customer, "appt-and-entra"));
        again.Should().Equal(ids);
        var created = await dbContext.AccessServices.AsNoTracking()
            .SingleAsync(s => s.Customer == customer && s.Name == "appt-and-entra");
        created.Profile.Should().Be(AccessServiceProfiles.Active);
        created.Label!["en"].Should().Equal("Enter an appointment key and sign in");
        created.RoleProviders.Select(p => p.Name).Should().BeEquivalentTo("entra", "appt");
    }

    [Fact]
    public async Task GetServicesDescription_AndEntry_CreatedServiceNameSuffixed_IfNameTaken()
    {
        const int customer = 9328;
        await AddProviderSet(customer, ("appt-and-entra", ["entra"]), ("appt", ["appt"]));

        var ids = await GetServiceIds(customer, "entra%2Bappt");

        ids.Should().Equal(ServiceId(customer, "appt-and-entra-2"));
    }

    [Fact]
    public async Task GetServicesDescription_AndEntry_CreatesOneService_IfConcurrentRequests()
    {
        const int customer = 9329;
        await AddProviderSet(customer, ("entra", ["entra"]), ("appt", ["appt"]), ("click", ["click"]));

        var results = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => GetServiceIds(customer, "entra%2Bappt%2Bclick")));

        results.Should().AllSatisfy(ids => ids.Should().Equal(ServiceId(customer, "appt-and-click-and-entra")));
        (await dbContext.AccessServices.CountAsync(s => s.Customer == customer)).Should().Be(4);
    }

    [Fact]
    public async Task GetServicesDescription_OrEntry_IgnoresServiceOfferingMoreProviders()
    {
        const int customer = 9327;
        await AddProviderSet(customer, ("entra", ["entra"]), ("all", ["entra", "appt"]));

        var ids = await GetServiceIds(customer, "entra,appt");

        ids.Should().Equal(ServiceId(customer, "entra"));
    }

    [Fact]
    public async Task GetServicesDescription_CreatesAtMostOneServicePerRequest()
    {
        const int customer = 9331;
        await AddProviderSet(customer, ("entra", ["entra"]), ("appt", ["appt"]), ("okta", ["okta"]));

        var first = await GetServiceIds(customer, "entra%2Bappt,entra%2Bokta");
        var second = await GetServiceIds(customer, "entra%2Bappt,entra%2Bokta");

        first.Should().Equal(ServiceId(customer, "appt-and-entra"), ServiceId(customer, "entra"),
            ServiceId(customer, "okta"));
        second.Should().Equal(ServiceId(customer, "appt-and-entra"), ServiceId(customer, "entra-and-okta"));
    }

    [Fact]
    public async Task GetServicesDescription_SkipsEntry_IfRoleUnknown()
    {
        const int customer = 9332;
        await AddProviderSet(customer, ("entra", ["entra"]), ("appt", ["appt"]));

        var ids = await GetServiceIds(customer, "entra%2Bunknown,appt");

        ids.Should().Equal(ServiceId(customer, "appt"));
    }

    [Fact]
    public async Task GetServicesDescription_UsesFirstByName_IfServicesOfferSameProviders()
    {
        const int customer = 9333;
        await AddProviderSet(customer, ("b-both", ["entra", "appt"]), ("a-both", ["entra", "appt"]));

        var ids = await GetServiceIds(customer, "entra%2Bappt");

        ids.Should().Equal(ServiceId(customer, "a-both"));
    }

    [Fact]
    public async Task GetServicesDescription_OrdersExternalThenInteractiveThenClickthrough()
    {
        const int customer = 9304;
        await AddProviderSet(customer, ("click1", ["click1"]), ("click2", ["click2"]), ("entra", ["entra"]),
            ("appt", ["appt"]), ("on-site", ["ip:room"]));

        var ids = await GetServiceIds(customer, "click1,entra,click2,appt,ip:room");

        ids.Should().Equal(ServiceId(customer, "on-site"), ServiceId(customer, "entra"), ServiceId(customer, "appt"),
            ServiceId(customer, "click1"), ServiceId(customer, "click2"));
    }

    private static string ServiceId(int customer, string name) => $"http://localhost/auth/v2/access/{customer}/{name}";

    private async Task<List<string>> GetServiceIds(int customer, string roles)
    {
        var path = $"services/{customer}/2/asset?roles=" + string.Join(",", roles.Split(',').Select(e =>
            string.Join("%2B", e.Split("%2B").Select(r => $"http://dlcs.test/{customer}/{r}"))));
        var response = await httpClient.GetAsync(path);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var probeService = (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeService2>();
        return probeService.Service!.Cast<AuthAccessService2>().Select(s => s.Id!).ToList();
    }

    /// <summary>
    /// Add a provider + role per distinct provider name (type from name: entra/okta Oidc, appt Appointment, click*
    /// Clickthrough, ip:* IpRestriction), and an access service per (name, providers)
    /// </summary>
    private async Task AddProviderSet(int customer, params (string Name, string[] Providers)[] services)
    {
        var providers = services.SelectMany(s => s.Providers).Distinct().ToDictionary(n => n, n =>
        {
            IProviderConfiguration config = n switch
            {
                "appt" => new AppointmentConfiguration { Config = RoleProviderType.Appointment },
                _ when n.StartsWith("click") => new ClickthroughConfiguration { Config = RoleProviderType.Clickthrough },
                _ when n.StartsWith("ip:") => new IpRestrictionConfiguration
                    { Config = RoleProviderType.IpRestriction, Ranges = ["10.0.0.0/24"] },
                _ => new OidcConfiguration { Config = RoleProviderType.Oidc },
            };
            return new RoleProvider
            {
                Id = Guid.NewGuid(), Customer = customer, Name = n,
                Configuration = new RoleProviderConfiguration { [RoleProviderConfiguration.DefaultKey] = config }
            };
        });
        await dbContext.RoleProviders.AddRangeAsync(providers.Values);
        await dbContext.Roles.AddRangeAsync(providers.Select(p => new Role
            { Id = $"http://dlcs.test/{customer}/{p.Key}", Customer = customer, Name = p.Key, RoleProviderId = p.Value.Id }));
        await dbContext.AccessServices.AddRangeAsync(services.Select(s => new AccessService
        {
            Id = Guid.NewGuid(), Customer = customer, Name = s.Name,
            Profile = s.Providers.All(n => n.StartsWith("ip:"))
                ? AccessServiceProfiles.External
                : AccessServiceProfiles.Active,
            RoleProviders = s.Providers.Select(n => providers[n]).ToList()
        }));
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();
    }

    private static HttpClient CreateGenericLocationWordingClient(string connectionString)
        => new AuthWebApplicationFactory()
            .WithConnectionString(connectionString)
            .WithConfigValue("UseGenericLocationWording", "true")
            .CreateClient();

    private async Task AddIpRestriction(int customer, string role, string? locationPhrase, LanguageMap? label,
        LanguageMap? errorHeading = null, LanguageMap? errorNote = null)
    {
        var roleProvider = new RoleProvider
        {
            Customer = customer,
            Name = "on-site",
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new IpRestrictionConfiguration
                {
                    Config = RoleProviderType.IpRestriction, Ranges = ["10.0.0.0/24"], LocationPhrase = locationPhrase
                }
            }
        };
        var accessService = new AccessService
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "on-site", Profile = AccessServiceProfiles.External,
            Label = label, RoleProviders = [roleProvider], AccessTokenErrorHeading = errorHeading,
            AccessTokenErrorNote = errorNote
        };
        await dbContext.AccessServices.AddAsync(accessService);
        await dbContext.Roles.AddAsync(new Role
        {
            Id = role, Customer = customer, Name = "ip-role", RoleProviderId = roleProvider.Id
        });
        await dbContext.SaveChangesAsync();
    }
}
