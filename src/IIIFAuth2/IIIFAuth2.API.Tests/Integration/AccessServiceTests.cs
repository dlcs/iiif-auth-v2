using System.Net;
using Amazon.SecretsManager;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using FakeItEasy;
using IIIF.Auth.V2;
using IIIF.Serialisation;
using IIIF.Presentation.V3.Strings;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Appointments;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Oidc;
using IIIFAuth2.API.Models.Domain;
using IIIFAuth2.API.Tests.TestingInfrastructure;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using IIIFAuth2.Tests.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IIIFAuth2.API.Tests.Integration;

[Trait("Category", "Integration")]
[Collection(DatabaseCollection.CollectionName)]
public class AccessServiceTests : IClassFixture<AuthWebApplicationFactory>
{
    private readonly HttpClient httpClient;
    private readonly AuthServicesContext dbContext;
    private readonly DatabaseFixture dbFixture;
    private static readonly IOAuthClient AuthClient = A.Fake<IOAuthClient>();

    public AccessServiceTests(AuthWebApplicationFactory factory, DatabaseFixture dbFixture)
    {
        dbContext = dbFixture.DbContext;
        this.dbFixture = dbFixture;
        httpClient = factory
            .WithConnectionString(dbFixture.ConnectionString)
            .WithTestServices(services => 
                services
                    .AddSingleton(A.Fake<IAmazonSecretsManager>())
                    .AddScoped<IOAuthClient>(_ => AuthClient))
            .CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

        dbFixture.CleanUp();
    }
    
    [Fact]
    public async Task AccessService_Returns400_IfOriginNotProvided()
    {
        // Arrange
        const string path = "/access/1/foo";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
    
    [Fact]
    public async Task AccessService_Returns404_IfAccessServiceNotFound()
    {
        // Arrange
        const string path = "/access/1/foo?origin=http://whatever.here";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
    
    [Fact]
    public async Task AccessService_Clickthrough_RendersSignificantGestureView_IfDifferentHost()
    {
        // Arrange
        const string path = "/access/99/clickthrough?origin=http://whatever.here";
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        var label = document.QuerySelector("p") as IHtmlParagraphElement;
        label.TextContent.Should().Be("Test-Message");
    }
    
    [Fact]
    public async Task AccessService_Clickthrough_RendersSignificantGestureView_WithRoleProvisionToken_IfDifferentHost()
    {
        // Arrange
        const string path = "/access/99/clickthrough?origin=http://whatever.here";
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());

        var hidden = document.QuerySelector("form>#SingleUseToken") as IHtmlInputElement;
        var hiddenValue = hidden!.Value;
        
        ExpiringToken.HasExpired(hiddenValue).Should().BeFalse("A valid expiring token is returned");

        var token = await dbContext.RoleProvisionTokens.SingleAsync(t => t.Id == hiddenValue);
        token.Roles.Should().ContainSingle(DatabaseFixture.ClickthroughRoleUri);
        token.Origin.Should().Be("http://whatever.here/");
        token.Used.Should().BeFalse();
    }
    
    [Fact]
    public async Task AccessService_Clickthrough_OnlyGrantsChosenProviderRoles_IfServiceOffersSeveral()
    {
        // Arrange - misconfigured service offering clickthrough with another provider. Customer specific to this
        // test as customer records are cached
        const int customer = 9401;
        var clickthrough = new RoleProvider
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "click",
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new ClickthroughConfiguration
                    { Config = RoleProviderType.Clickthrough }
            }
        };
        var oidc = new RoleProvider
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "oidc",
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new OidcConfiguration { Config = RoleProviderType.Oidc }
            }
        };
        await dbContext.AccessServices.AddAsync(new AccessService
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "mixed", Profile = AccessServiceProfiles.Active,
            RoleProviders = [clickthrough, oidc]
        });
        await dbContext.Roles.AddRangeAsync(
            new Role { Id = "click-role", Customer = customer, Name = "click", RoleProviderId = clickthrough.Id },
            new Role { Id = "oidc-role", Customer = customer, Name = "oidc", RoleProviderId = oidc.Id });
        await dbContext.SaveChangesAsync();

        // Act
        var response =
            await httpClient.GetAsync($"/access/{customer}/mixed/click?origin=http://whatever.here");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        var tokenId = (document.QuerySelector("form>#SingleUseToken") as IHtmlInputElement)!.Value;
        var token = await dbContext.RoleProvisionTokens.SingleAsync(t => t.Id == tokenId);
        token.Roles.Should().Equal("click-role");
    }

    [Fact]
    public async Task AccessService_Clickthrough_CreatesSessionAndSetsCookie_IfSameHost()
    {
        // Arrange
        var path = $"/access/99/clickthrough?origin={httpClient.BaseAddress}";
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response.Headers.Should().ContainKey("Set-Cookie");
        var cookie = response.Headers.SingleOrDefault(header => header.Key == "Set-Cookie").Value.First();
        cookie.Should()
            .StartWith("dlcs-auth2-99")
            .And.Contain("samesite=none")
            .And.Contain("secure;")
            .And.Contain("httponly");
        
        // E.g. dlcs-token-99=id%3D76e7d9fb-99ab-4b4f-87b0-f2e3f0e9664e; expires=Tue, 14 Sep 2021 16:53:53 GMT; domain=localhost; path=/; secure; samesite=none
        var toRemoveLength = "dlcs-auth2-99id%3D".Length;
        var cookieId = cookie.Substring(toRemoveLength + 1, cookie.IndexOf(';') - toRemoveLength - 1);
        
        var authToken = await dbContext.SessionUsers.SingleAsync(at => at.CookieId == cookieId);
        authToken.Expires.Should().NotBeBefore(DateTime.UtcNow);
        authToken.Customer.Should().Be(99);
    }
    
    [Fact]
    public async Task AccessService_Clickthrough_CreatesSessionAndSetsCookie_IfSameHost_ObeysXForwardedProto()
    {
        // Arrange
        var baseAddress = httpClient.BaseAddress!.ToString().Replace("http://", "https://");
        var path = $"/access/99/clickthrough?origin={baseAddress}";
            
        // Act
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("x-forwarded-proto", "https");
        var response = await httpClient.SendAsync(request);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response.Headers.Should().ContainKey("Set-Cookie");
        var cookie = response.Headers.SingleOrDefault(header => header.Key == "Set-Cookie").Value.First();
        cookie.Should()
            .StartWith("dlcs-auth2-99")
            .And.Contain("samesite=none")
            .And.Contain("secure;")
            .And.Contain("httponly");
        
        // E.g. dlcs-token-99=id%3D76e7d9fb-99ab-4b4f-87b0-f2e3f0e9664e; expires=Tue, 14 Sep 2021 16:53:53 GMT; domain=localhost; path=/; secure; samesite=none
        var toRemoveLength = "dlcs-auth2-99id%3D".Length;
        var cookieId = cookie.Substring(toRemoveLength + 1, cookie.IndexOf(';') - toRemoveLength - 1);
        
        var authToken = await dbContext.SessionUsers.SingleAsync(at => at.CookieId == cookieId);
        authToken.Expires.Should().NotBeBefore(DateTime.UtcNow);
        authToken.Customer.Should().Be(99);
    }
    
    [Fact]
    public async Task AccessService_Clickthrough_CreatesSessionAndSetsCookie_IfDifferentHost_ButMatchesCookieHost()
    {
        // Arrange
        var path = $"/access/99/clickthrough?origin=https://{DatabaseFixture.CookieDomain}";
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response.Headers.Should().ContainKey("Set-Cookie");
        var cookie = response.Headers.SingleOrDefault(header => header.Key == "Set-Cookie").Value.First();
        cookie.Should()
            .StartWith("dlcs-auth2-99")
            .And.Contain("samesite=none")
            .And.Contain("secure;")
            .And.Contain("httponly");
        
        // E.g. dlcs-token-99=id%3D76e7d9fb-99ab-4b4f-87b0-f2e3f0e9664e; expires=Tue, 14 Sep 2021 16:53:53 GMT; domain=localhost; path=/; secure; samesite=none
        var toRemoveLength = "dlcs-auth2-99id%3D".Length;
        var cookieId = cookie.Substring(toRemoveLength + 1, cookie.IndexOf(';') - toRemoveLength - 1);
        
        var authToken = await dbContext.SessionUsers.SingleAsync(at => at.CookieId == cookieId);
        authToken.Expires.Should().NotBeBefore(DateTime.UtcNow);
        authToken.Customer.Should().Be(99);
    }
    
    [Fact]
    public async Task AccessService_Clickthrough_CreatesSessionAndSetsCookie_IfDifferentHost_ButSubdomainOfCookieHost()
    {
        // Arrange
        var path = $"/access/99/clickthrough?origin=https://iiif.{DatabaseFixture.CookieDomain}";
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response.Headers.Should().ContainKey("Set-Cookie");
        var cookie = response.Headers.SingleOrDefault(header => header.Key == "Set-Cookie").Value.First();
        cookie.Should()
            .StartWith("dlcs-auth2-99")
            .And.Contain("samesite=none")
            .And.Contain("secure;")
            .And.Contain("httponly");
        
        // E.g. dlcs-token-99=id%3D76e7d9fb-99ab-4b4f-87b0-f2e3f0e9664e; expires=Tue, 14 Sep 2021 16:53:53 GMT; domain=localhost; path=/; secure; samesite=none
        var toRemoveLength = "dlcs-auth2-99id%3D".Length;
        var cookieId = cookie.Substring(toRemoveLength + 1, cookie.IndexOf(';') - toRemoveLength - 1);
        
        var authToken = await dbContext.SessionUsers.SingleAsync(at => at.CookieId == cookieId);
        authToken.Expires.Should().NotBeBefore(DateTime.UtcNow);
        authToken.Customer.Should().Be(99);
    }
    
    [Fact]
    public async Task AccessService_Clickthrough_RendersWindowClose_IfSameHost()
    {
        // Arrange
        var path = $"/access/99/clickthrough?origin={httpClient.BaseAddress}";
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        var label = document.QuerySelector("p:nth-child(2)") as IHtmlParagraphElement;
        label.TextContent.Should().Be("This window should close automatically...");
    }

    [Fact]
    public async Task AccessService_IpRestriction_RendersWindowClose()
    {
        // Arrange
        var path = $"/access/99/{DatabaseFixture.IpRestrictionService}?origin={httpClient.BaseAddress}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        var label = document.QuerySelector("p:nth-child(2)") as IHtmlParagraphElement;
        label.TextContent.Should().Be("This window should close automatically...");
        (await dbContext.SessionUsers.AnyAsync()).Should().BeFalse("no session created for IpRestriction");
    }

    [Fact]
    public async Task AccessService_Appointment_RendersAppointmentKeyForm()
    {
        // Arrange
        var origin = httpClient.BaseAddress!.ToString();
        var path = $"/access/99/{DatabaseFixture.AppointmentService}?origin={origin}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        document.Title.Should().Be(DatabaseFixture.AppointmentGestureTitle);
        document.QuerySelector("p")!.TextContent.Should().Be(DatabaseFixture.AppointmentGestureMessage);
        document.QuerySelector(".error").Should().BeNull();

        var form = document.QuerySelector("form") as IHtmlFormElement;
        form!.Method.Should().BeEquivalentTo("post");
        form.Action.Should().EndWith($"/auth/v2/access/99/{DatabaseFixture.AppointmentService}");
        (form.QuerySelector("input[name=appointmentKey]") as IHtmlInputElement)!.Type.Should().Be("text");
        (form.QuerySelector("input[name=origin]") as IHtmlInputElement)!.Value.Should().Be(origin);

        (await dbContext.SessionUsers.AnyAsync()).Should().BeFalse("session is only created when key is posted");
    }

    [Fact]
    public async Task AccessService_Oidc_ReturnsRedirectToLoginUrl()
    {
        // Arrange
        var path = $"/access/99/oidc?origin={httpClient.BaseAddress}";
        var authUri = new Uri("http://sample.idp/authorize");
        A.CallTo(() => AuthClient.GetAuthLoginUrl(A<OidcConfiguration>._, A<Uri>._, A<string>._, A<CancellationToken>._))
            .Returns(authUri);
        
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location.Should().Be(authUri);
    }

    [Fact]
    public async Task AccessService_MultipleProviders_RendersSteps()
    {
        // Arrange
        var origin = httpClient.BaseAddress!.ToString();
        var path = $"/access/99/{DatabaseFixture.CombinedService}?origin={origin}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.Title.Should().Be(DatabaseFixture.CombinedServiceLabel);
        document.QuerySelector("form").Should().BeNull("no provider chosen yet");

        var links = document.QuerySelectorAll("a").Cast<IHtmlAnchorElement>()
            .ToDictionary(a => a.TextContent, a => a.Href);
        var expected = new Dictionary<string, string>
        {
            ["Test-Title"] = DatabaseFixture.OidcService,
            [DatabaseFixture.AppointmentGestureTitle] = DatabaseFixture.AppointmentService,
        };
        links.Keys.Should().BeEquivalentTo(expected.Keys);
        foreach (var (label, providerName) in expected)
        {
            var uri = new Uri(links[label]);
            uri.AbsolutePath.Should().Be($"/auth/v2/access/99/{DatabaseFixture.CombinedService}/{providerName}");
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            query["origin"].ToString().Should().Be(origin);
        }
    }

    [Fact]
    public async Task AccessService_MultipleProviders_UsesLinkLabelAndOrdinal()
    {
        // Arrange - customer specific to this test as customer records are cached
        const int customer = 9403;
        RoleProvider Provider(string name, IProviderConfiguration configuration) => new()
        {
            Id = Guid.NewGuid(), Customer = customer, Name = name,
            Configuration = new RoleProviderConfiguration { [RoleProviderConfiguration.DefaultKey] = configuration }
        };
        var entra = Provider("entra",
            new OidcConfiguration { Config = RoleProviderType.Oidc, GestureTitle = "Entra gesture title" });
        var okta = Provider("okta", new OidcConfiguration { Config = RoleProviderType.Oidc });
        var appointment = Provider("appointment", new AppointmentConfiguration { Config = RoleProviderType.Appointment });
        await dbContext.RoleProviders.AddRangeAsync(entra, okta, appointment);
        await dbContext.AccessServices.AddAsync(new AccessService
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "sign-in", Profile = AccessServiceProfiles.Active,
            RoleProviderLinks =
            [
                new AccessServiceRoleProvider { RoleProviderId = entra.Id, Ordinal = 2 },
                new AccessServiceRoleProvider { RoleProviderId = okta.Id },
                new AccessServiceRoleProvider
                {
                    RoleProviderId = appointment.Id, Ordinal = 1, Label = new LanguageMap("en", "Use your booking key")
                },
            ]
        });
        await dbContext.SaveChangesAsync();

        // Act
        var response = await httpClient.GetAsync($"/access/{customer}/sign-in?origin=http://whatever.here");

        // Assert - ordered by ordinal, unset last. Label from link, else gestureTitle, else default
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.QuerySelectorAll("a").Select(a => a.TextContent).Should()
            .Equal("Use your booking key", "Entra gesture title", RoleProviderService.DefaultSignInLabel);
    }

    [Fact]
    public async Task AccessService_MultipleProviders_RedirectsToLoginUrl_WithProviderCallback_IfOidcProviderChosen()
    {
        // Arrange
        var path =
            $"/access/99/{DatabaseFixture.CombinedService}/{DatabaseFixture.OidcService}?origin={httpClient.BaseAddress}";
        var authUri = new Uri("http://sample.idp/authorize");
        A.CallTo(() => AuthClient.GetAuthLoginUrl(A<OidcConfiguration>._,
                A<Uri>.That.Matches(u => u.AbsolutePath == $"/access/99/{DatabaseFixture.OidcService}/oauth2/callback"),
                A<string>._,
                A<CancellationToken>._))
            .Returns(authUri);

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location.Should().Be(authUri);
    }

    [Fact]
    public async Task AccessService_MultipleProviders_RendersAppointmentKeyForm_IfAppointmentProviderChosen()
    {
        // Arrange
        var path =
            $"/access/99/{DatabaseFixture.CombinedService}/{DatabaseFixture.AppointmentService}?origin={httpClient.BaseAddress}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        var form = document.QuerySelector("form") as IHtmlFormElement;
        form!.Action.Should().EndWith($"/auth/v2/access/99/{DatabaseFixture.CombinedService}");
    }

    [Fact]
    public async Task AccessService_Returns404_IfProviderNotOfferedByService()
    {
        // Arrange
        var notOffered = $"/access/99/{DatabaseFixture.CombinedService}/{DatabaseFixture.ClickthroughService}?origin={httpClient.BaseAddress}";
        var unknown = $"/access/99/{DatabaseFixture.CombinedService}/unknown?origin={httpClient.BaseAddress}";

        // Act
        var notOfferedResponse = await httpClient.GetAsync(notOffered);
        var unknownResponse = await httpClient.GetAsync(unknown);

        // Assert
        notOfferedResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknownResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await dbContext.SessionUsers.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_MultipleProviders_CreatesSession()
    {
        // Arrange
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = httpClient.BaseAddress!.ToString()
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_MultipleProviders_CreatesSession);
        var path =
            $"/access/99/{DatabaseFixture.CombinedService}/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}";
        A.CallTo(() =>
                AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                    A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect, "returns to the steps");
        var cookieId = GetCookieId(response);
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync(su => su.CookieId == cookieId);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.OidcRoleUri);
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_ProviderCallback_UsesTokensAccessService()
    {
        // Arrange - called back to the provider's URL, sign-in started from the service requiring all
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = httpClient.BaseAddress!.ToString(), RoleProviderId = dbFixture.OidcRoleProviderId,
            AccessServiceId = dbFixture.CombinedAccessId
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_ProviderCallback_UsesTokensAccessService);
        var callbackPath = $"/access/99/{DatabaseFixture.OidcService}/oauth2/callback";
        A.CallTo(() => AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._,
                A<Uri>.That.Matches(u => u.AbsolutePath == callbackPath), code, A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });

        // Act
        var response = await httpClient.GetAsync(
            $"{callbackPath}?state={Uri.EscapeDataString(stateToken.Id)}&code={code}");

        // Assert - returns to the steps of the service sign-in started from
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.AbsolutePath.Should().Be($"/auth/v2/access/99/{DatabaseFixture.CombinedService}");
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_LegacyServiceCallback_ExchangesCodeWithServiceUrl()
    {
        // Arrange - sign-in started before callbacks were per provider: no service on token, service URL called back
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = httpClient.BaseAddress!.ToString(), RoleProviderId = dbFixture.OidcRoleProviderId
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_LegacyServiceCallback_ExchangesCodeWithServiceUrl);
        var callbackPath = $"/access/99/{DatabaseFixture.CombinedService}/oauth2/callback";
        A.CallTo(() => AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._,
                A<Uri>.That.Matches(u => u.AbsolutePath == callbackPath), code, A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });

        // Act
        var response = await httpClient.GetAsync(
            $"{callbackPath}?state={Uri.EscapeDataString(stateToken.Id)}&code={code}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect, "returns to the steps");
        var cookieId = GetCookieId(response);
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync(su => su.CookieId == cookieId);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.OidcRoleUri);
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_ReturnsError_IfCallbackNameNotProviderOrService()
    {
        // Arrange - token is for the oidc provider of the combined service, called back to the clickthrough's name
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = httpClient.BaseAddress!.ToString(), RoleProviderId = dbFixture.OidcRoleProviderId,
            AccessServiceId = dbFixture.CombinedAccessId
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();

        const string code = nameof(AccessService_OAuth2Callback_ReturnsError_IfCallbackNameNotProviderOrService);

        // Act
        var response = await httpClient.GetAsync(
            $"/access/99/{DatabaseFixture.ClickthroughService}/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
        A.CallTo(() => AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
            A<CancellationToken>._)).MustNotHaveHappened();
        (await dbContext.SessionUsers.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task AccessService_Oidc_RecordsRoleProviderOnStateToken()
    {
        // Arrange
        var path =
            $"/access/99/{DatabaseFixture.CombinedService}/{DatabaseFixture.OidcService}?origin={httpClient.BaseAddress}";
        string? state = null;
        A.CallTo(() => AuthClient.GetAuthLoginUrl(A<OidcConfiguration>._,
                A<Uri>.That.Matches(u => u.AbsolutePath == $"/access/99/{DatabaseFixture.OidcService}/oauth2/callback"),
                A<string>._,
                A<CancellationToken>._))
            .Invokes((OidcConfiguration _, Uri _, string s, CancellationToken _) => state = s)
            .Returns(new Uri("http://sample.idp/authorize"));

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var token = await dbContext.RoleProvisionTokens.AsNoTracking().SingleAsync(t => t.Id == state);
        token.RoleProviderId.Should().Be(dbFixture.OidcRoleProviderId);
        token.AccessServiceId.Should().Be(dbFixture.CombinedAccessId);
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_UsesStateTokenRoleProvider_IfServiceOffersSeveralOidc()
    {
        // Arrange - customer specific to this test as customer records are cached
        const int customer = 9402;
        RoleProvider Oidc(string clientId) => new()
        {
            Id = Guid.NewGuid(), Customer = customer, Name = clientId,
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new OidcConfiguration
                {
                    Config = RoleProviderType.Oidc, Provider = "auth0", Domain = "http://idp.test",
                    ClientId = clientId, ClientSecret = "secret", ClaimType = "roles"
                }
            }
        };
        var okta = Oidc("okta");
        var entra = Oidc("entra");
        await dbContext.AccessServices.AddAsync(new AccessService
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "staff", Profile = AccessServiceProfiles.Active,
            RoleProviders = [okta, entra]
        });
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = customer, Used = false,
            Origin = "http://whatever.here/", RoleProviderId = entra.Id
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_UsesStateTokenRoleProvider_IfServiceOffersSeveralOidc);
        A.CallTo(() => AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                A<CancellationToken>._))
            .ReturnsLazily((OidcConfiguration c, Uri _, string _, CancellationToken _) =>
                new List<string> { $"{c.ClientId}-role" });

        // Act
        var response = await httpClient.GetAsync(
            $"/access/{customer}/staff/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}");

        // Assert - different host so roles are on the significant gesture token
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        var tokenId = (document.QuerySelector("form>#SingleUseToken") as IHtmlInputElement)!.Value;
        var token = await dbContext.RoleProvisionTokens.AsNoTracking().SingleAsync(t => t.Id == tokenId);
        token.Roles.Should().Equal("entra-role");
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_RendersWindowClose_IfStateTokenRoleProviderNotOffered()
    {
        // Arrange
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = httpClient.BaseAddress!.ToString(), RoleProviderId = dbFixture.ClickthroughRoleProviderId
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_RendersWindowClose_IfStateTokenRoleProviderNotOffered);
        var path =
            $"/access/99/{DatabaseFixture.CombinedService}/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}";

        // Act
        var response = await httpClient.GetAsync(path);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
        A.CallTo(() => AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
            A<CancellationToken>._)).MustNotHaveHappened();
        (await dbContext.SessionUsers.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_ReturnsWindowClose_IfStateUnknown_AndNameNotAService()
    {
        // Arrange - a callback name can be a provider's, which isn't a service, so an unknown state is an error not 404
        const string path = "/access/99/foo/oauth2/callback?state=value&code=12345";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
    }
    
    [Fact]
    public async Task AccessService_OAuth2Callback_Returns_WindowClose_IfStateUnknown()
    {
        // Arrange
        const string path = "/access/99/oidc/oauth2/callback?state=value&code=12345";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        var label = document.QuerySelector("p:nth-child(2)") as IHtmlParagraphElement;
        label.TextContent.Should().Be("This window should close automatically...");
    }
    
    [Fact]
    public async Task AccessService_OAuth2Callback_Returns_WindowClose_IfStateUsed()
    {
        // Arrange
        var token = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = true, Origin = "http://wherever"
        };
        await dbContext.RoleProvisionTokens.AddAsync(token);
        await dbContext.SaveChangesAsync();
        var path = $"/access/99/oidc/oauth2/callback?state={Uri.EscapeDataString(token.Id)}&code=12345";
            
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        var label = document.QuerySelector("p:nth-child(2)") as IHtmlParagraphElement;
        label.TextContent.Should().Be("This window should close automatically...");
    }
    
    [Fact]
    public async Task AccessService_OAuth2Callback_RendersSignificantGestureView_MarksStateTokenAsUsed()
    {
        // Arrange
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false, Origin = "http://whatever.here"
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code =
            nameof(AccessService_OAuth2Callback_RendersSignificantGestureView_WithRoleProvisionToken_IfDifferentHost);
        var path = $"/access/99/oidc/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}";
        A.CallTo(() =>
                AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                    A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await dbContext.Entry(stateToken).ReloadAsync();
        stateToken.Used.Should().BeTrue();
    }
    
    [Fact]
    public async Task AccessService_OAuth2Callback_RendersSignificantGestureView_WithRoleProvisionToken_IfDifferentHost()
    {
        // Arrange
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false, Origin = "http://whatever.here"
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code =
            nameof(AccessService_OAuth2Callback_RendersSignificantGestureView_WithRoleProvisionToken_IfDifferentHost);
        var path = $"/access/99/oidc/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}";
        A.CallTo(() =>
                AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                    A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());

        var hidden = document.QuerySelector("form>#SingleUseToken") as IHtmlInputElement;
        var hiddenValue = hidden!.Value;
        
        ExpiringToken.HasExpired(hiddenValue).Should().BeFalse("A valid expiring token is returned");

        var token = await dbContext.RoleProvisionTokens.SingleAsync(t => t.Id == hiddenValue);
        token.Roles.Should().ContainSingle(DatabaseFixture.ClickthroughRoleUri);
        token.Origin.Should().Be("http://whatever.here/");
        token.Used.Should().BeFalse();
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_SignificantGestureToken_RecordsStateTokenService()
    {
        // Arrange
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = "http://whatever.here", RoleProviderId = dbFixture.OidcRoleProviderId,
            AccessServiceId = dbFixture.OidcAccessId
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_SignificantGestureToken_RecordsStateTokenService);
        A.CallTo(() => AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code, A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });

        // Act
        var response = await httpClient.GetAsync(
            $"/access/99/oidc/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}");

        // Assert
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        var gestureToken = ((IHtmlInputElement)document.QuerySelector("form>#SingleUseToken")!).Value;
        (await dbContext.RoleProvisionTokens.AsNoTracking().SingleAsync(t => t.Id == gestureToken))
            .AccessServiceId.Should().Be(dbFixture.OidcAccessId);
    }
    
    [Fact]
    public async Task AccessService_OAuth2Callback_CreatesSessionAndSetsCookie_IfSameHost()
    {
        // Arrange
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false, Origin = httpClient.BaseAddress.ToString()
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_CreatesSessionAndSetsCookie_IfSameHost);
        var path = $"/access/99/oidc/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}";
        A.CallTo(() =>
                AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                    A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response.Headers.Should().ContainKey("Set-Cookie");
        var cookie = response.Headers.SingleOrDefault(header => header.Key == "Set-Cookie").Value.First();
        cookie.Should()
            .StartWith("dlcs-auth2-99")
            .And.Contain("samesite=none")
            .And.Contain("secure;")
            .And.Contain("httponly");
        
        // E.g. dlcs-token-99=id%3D76e7d9fb-99ab-4b4f-87b0-f2e3f0e9664e; expires=Tue, 14 Sep 2021 16:53:53 GMT; domain=localhost; path=/; secure; samesite=none
        var toRemoveLength = "dlcs-auth2-99id%3D".Length;
        var cookieId = cookie.Substring(toRemoveLength + 1, cookie.IndexOf(';') - toRemoveLength - 1);
        
        var authToken = await dbContext.SessionUsers.SingleAsync(at => at.CookieId == cookieId);
        authToken.Expires.Should().NotBeBefore(DateTime.UtcNow);
        authToken.Customer.Should().Be(99);
    }
    
    [Fact]
    public async Task AccessService_Oidc_RendersWindowClose_IfSameHost()
    {
        // Arrange
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false, Origin = httpClient.BaseAddress.ToString()
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_Oidc_RendersWindowClose_IfSameHost);
        var path = $"/access/99/oidc/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}";
        A.CallTo(() =>
                AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                    A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });
            
        // Act
        var response = await httpClient.GetAsync(path);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        var label = document.QuerySelector("p:nth-child(2)") as IHtmlParagraphElement;
        label.TextContent.Should().Be("This window should close automatically...");
    }

    [Fact]
    public async Task SignificantGesture_Returns400_IfNoSingleUseToken()
    {
        // Arrange
        const string path = "/access/99/gesture";
            
        // Act
        var formContent = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>()
        });
        var response = await httpClient.PostAsync(path, formContent);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SignificantGesture_RendersWindowClose_WithError_IfTokenExpired()
    {
        // Arrange
        const string path = "/access/99/gesture";
        var expiredToken = ExpiringToken.GenerateNewToken(DateTime.UtcNow.AddHours(-1));
            
        // Act
        var formContent = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("singleUseToken", expiredToken)
        });
        var response = await httpClient.PostAsync(path, formContent);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        await ValidateWindowCloseWithError(response);
    }
    
    [Fact]
    public async Task SignificantGesture_RendersWindowClose_WithError_IfTokenValidButNotInDatabase()
    {
        // Arrange
        const string path = "/access/99/gesture";
        var expiredToken = ExpiringToken.GenerateNewToken(DateTime.UtcNow.AddHours(1));
            
        // Act
        var formContent = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("singleUseToken", expiredToken)
        });
        var response = await httpClient.PostAsync(path, formContent);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        await ValidateWindowCloseWithError(response);
    }
    
    [Fact]
    public async Task SignificantGesture_RendersWindowClose_WithError_IfTokenValidButUsed()
    {
        // Arrange
        const string path = "/access/99/gesture";
        var validToken = ExpiringToken.GenerateNewToken(DateTime.UtcNow.AddHours(1));
        await dbContext.RoleProvisionTokens.AddAsync(CreateToken(validToken, true, Array.Empty<string>()));
        await dbContext.SaveChangesAsync();
            
        // Act
        var formContent = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("singleUseToken", validToken)
        });
        var response = await httpClient.PostAsync(path, formContent);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        await ValidateWindowCloseWithError(response);
    }
    
    [Fact]
    public async Task SignificantGesture_CreatesSession_AndSetsCookie_AndMarksTokenAsUsed()
    {
        // Arrange
        const string path = "/access/99/gesture";
        var validToken = ExpiringToken.GenerateNewToken(DateTime.UtcNow.AddHours(1));
        var roles = new string[] { DatabaseFixture.ClickthroughRoleUri };
        var tokenEntity = await dbContext.RoleProvisionTokens.AddAsync(CreateToken(validToken, false, roles));
        var beforeVersion = tokenEntity.Entity.Version;
        await dbContext.SaveChangesAsync();
        
        // Act
        var formContent = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("singleUseToken", validToken)
        });
        var response = await httpClient.PostAsync(path, formContent);
        
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response.Headers.Should().ContainKey("Set-Cookie");
        var cookie = response.Headers.Single(header => header.Key == "Set-Cookie").Value.First();
        cookie.Should()
            .StartWith("dlcs-auth2-99")
            .And.Contain("samesite=none")
            .And.Contain("secure;")
            .And.Contain("httponly");
        
        // E.g. dlcs-token-99=id%3D76e7d9fb-99ab-4b4f-87b0-f2e3f0e9664e; expires=Tue, 14 Sep 2021 16:53:53 GMT; domain=localhost; path=/; secure; samesite=none
        var toRemoveLength = "dlcs-auth2-99id%3D".Length;
        var cookieId = cookie.Substring(toRemoveLength + 1, cookie.IndexOf(';') - toRemoveLength - 1);
        
        var authToken = await dbContext.SessionUsers.SingleAsync(at => at.CookieId == cookieId);
        authToken.Expires.Should().NotBeBefore(DateTime.UtcNow);
        authToken.Customer.Should().Be(99);
        authToken.Roles.Should().BeEquivalentTo(roles);
        authToken.Origin.Should().Be("http://localhost");
        
        await dbContext.Entry(tokenEntity.Entity).ReloadAsync();
        tokenEntity.Entity.Used.Should().BeTrue("token is now used");
        tokenEntity.Entity.Version.Should().NotBe(beforeVersion);
    }

    [Fact]
    public async Task Logout_Returns200_IfNoCookieProvided()
    {
        // Arrange
        const string path = "/access/99/clickthrough/logout";
        
        // Act
        var response = await httpClient.GetAsync(path);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.QuerySelector("p")!.TextContent.Should().Be("You have been logged out");
        AssertCloseWindow(document);
    }
    
    [Fact]
    public async Task Logout_Returns200_IfCookieProvided_ButInvalidFormat()
    {
        // Arrange
        const string path = "/access/99/clickthrough/logout";
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", "dlcs-auth2-99=unexpected-value;");
        
        // Act
        var response = await httpClient.SendAsync(request);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
    
    [Fact]
    public async Task Logout_Returns200_IfCookieProvidedWithId_ButIdNotInDatabase()
    {
        // Arrange
        const string path = "/access/99/clickthrough/logout";
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", "dlcs-auth2-99=id=123456789;");
        
        // Act
        var response = await httpClient.SendAsync(request);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
    
    [Fact]
    public async Task Logout_Returns200_AndMarksAsExpired_IfCookieValid_AndInDatabase()
    {
        // Arrange
        const string cookieId = nameof(Logout_Returns200_AndMarksAsExpired_IfCookieValid_AndInDatabase);
        var sessionUser =
            await dbContext.SessionUsers.AddAsync(CreateSessionUser(cookieId, expires: DateTime.UtcNow.AddHours(1)));
        await dbContext.SaveChangesAsync();
        
        const string path = "/access/99/clickthrough/logout";
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"dlcs-auth2-99=id={cookieId};");
        
        // Act
        var response = await httpClient.SendAsync(request);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await dbContext.Entry(sessionUser.Entity).ReloadAsync();
        sessionUser.Entity.LastChecked.Should().HaveValue();
        sessionUser.Entity.Expires.Should().BeBefore(DateTime.UtcNow);
    }
    
    [Fact]
    public async Task Logout_SetsExpiredCookie_IfCookieValid()
    {
        // Arrange
        const string cookieId = nameof(Logout_SetsExpiredCookie_IfCookieValid);
        await dbContext.SessionUsers.AddAsync(CreateSessionUser(cookieId));
        await dbContext.SaveChangesAsync();
        
        const string path = "/access/99/clickthrough/logout";
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"dlcs-auth2-99=id={cookieId};");
        
        // Act
        var response = await httpClient.SendAsync(request);
            
        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response.Headers.Should().ContainKey("Set-Cookie");
        var cookie = response.Headers.SingleOrDefault(header => header.Key == "Set-Cookie").Value.First();

        var expires = DateTime.Parse(cookie.Split(';').Single(c => c.Trim().StartsWith("expires")).Split('=')[1]);
        expires.Should().BeBefore(DateTime.UtcNow);
    }

    private static async Task ValidateWindowCloseWithError(HttpResponseMessage response)
    {
        var htmlParser = new HtmlParser();
        var document = htmlParser.ParseDocument(await response.Content.ReadAsStreamAsync());
        var err = document.QuerySelector("p") as IHtmlParagraphElement;
        err.TextContent.Should().Be("Token invalid or expired");
        var label = document.QuerySelector("p:nth-child(2)") as IHtmlParagraphElement;
        label.TextContent.Should().Be("This window should close automatically...");
    }

    private static RoleProvisionToken CreateToken(string token, bool used, string[] roles)
        => new()
        {
            Id = token, Created = DateTime.UtcNow, Customer = 99, Roles = roles.ToList(), Used = used,
            Origin = "http://localhost"
        };
    
    private static SessionUser CreateSessionUser(string cookieId, int customer = 99, DateTime? expires = null)
        => new()
        {
            Id = Guid.NewGuid(),
            CookieId = cookieId,
            AccessToken = "found-access-token",
            Customer = 99,
            Created = DateTime.UtcNow,
            Roles = new List<string> { "foo" },
            Expires = expires ?? DateTime.UtcNow.AddMinutes(5),
            Origin = "http://localhost/",
            LastChecked = null
        };
    [Fact]
    public async Task AppointmentKey_Returns404_IfAccessServiceNotFound()
    {
        var response = await PostAppointmentKey("foo", "a5rf65ne99pa");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AppointmentKey_Returns404_IfAccessServiceNotAppointment()
    {
        var response = await PostAppointmentKey(DatabaseFixture.ClickthroughService, "a5rf65ne99pa");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await dbContext.SessionUsers.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task AppointmentKey_ValidKey_NoCookie_CreatesSessionWithAppointment()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AppointmentKey_ValidKey_NoCookie_CreatesSessionWithAppointment));

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, $"  {appointment.Token} ");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);

        var cookieId = GetCookieId(response);
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync(su => su.CookieId == cookieId);
        session.Roles.Should().BeEmpty("appointment roles are never stored on session");
        session.Origin.Should().Be(httpClient.BaseAddress!.ToString());
        var sessionAppointment = await dbContext.SessionAppointments.AsNoTracking().SingleAsync();
        sessionAppointment.SessionUserId.Should().Be(session.Id);
        sessionAppointment.AppointmentId.Should().Be(appointment.Id);
    }

    [Fact]
    public async Task AppointmentKey_ValidKey_ExistingSession_AddsAppointmentToSession()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AppointmentKey_ValidKey_ExistingSession_AddsAppointmentToSession));
        var existing = await CreateSession([DatabaseFixture.ClickthroughRoleUri]);

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, appointment.Token,
            existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
        GetCookieId(response).Should().Be(existing.CookieId, "cookie re-issued for existing session");

        var sessions = await dbContext.SessionUsers.AsNoTracking().ToListAsync();
        sessions.Should().ContainSingle().Which.Roles.Should().BeEquivalentTo(DatabaseFixture.ClickthroughRoleUri);
        var sessionAppointment = await dbContext.SessionAppointments.AsNoTracking().SingleAsync();
        sessionAppointment.SessionUserId.Should().Be(existing.Id);
        sessionAppointment.AppointmentId.Should().Be(appointment.Id);
    }

    [Fact]
    public async Task AppointmentKey_ValidKey_ExistingSessionAlreadyHasAppointment_NoDuplicate()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AppointmentKey_ValidKey_ExistingSessionAlreadyHasAppointment_NoDuplicate));
        var existing = await CreateSession([], appointment.Id);

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, appointment.Token,
            existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
        (await dbContext.SessionUsers.CountAsync()).Should().Be(1);
        (await dbContext.SessionAppointments.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task AppointmentKey_ValidKey_ExpiredSession_CreatesNewSession()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AppointmentKey_ValidKey_ExpiredSession_CreatesNewSession));
        var existing = await CreateSession([DatabaseFixture.ClickthroughRoleUri],
            expires: DateTime.UtcNow.AddMinutes(-1));

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, appointment.Token,
            existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var cookieId = GetCookieId(response);
        cookieId.Should().NotBe(existing.CookieId);
        var newSession = await dbContext.SessionUsers.AsNoTracking().SingleAsync(su => su.CookieId == cookieId);
        (await dbContext.SessionAppointments.AsNoTracking().SingleAsync()).SessionUserId.Should().Be(newSession.Id);
    }

    [Theory]
    [InlineData("unknown-key")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AppointmentKey_UnknownKey_RendersFormWithError(string key)
    {
        // Arrange
        await CreateAppointment(nameof(AppointmentKey_UnknownKey_RendersFormWithError));

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, key);

        // Assert
        await AssertFormWithError(response, AppointmentProviderHandler.UnknownKeyError);
    }

    [Fact]
    public async Task AppointmentKey_KeyForDifferentCustomer_RendersFormWithError()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AppointmentKey_KeyForDifferentCustomer_RendersFormWithError),
            a => a.Customer = 100);

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, appointment.Token);

        // Assert
        await AssertFormWithError(response, AppointmentProviderHandler.UnknownKeyError);
    }

    [Fact]
    public async Task AppointmentKey_EndedAppointment_RendersFormWithError()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AppointmentKey_EndedAppointment_RendersFormWithError),
            a => a.End = DateTime.UtcNow.AddMinutes(-1));

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, appointment.Token);

        // Assert
        await AssertFormWithError(response, AppointmentProviderHandler.EndedError);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AppointmentKey_NotStartedOrInactive_Accepted(bool notStarted, bool inactive)
    {
        // Arrange
        var appointment = await CreateAppointment($"{nameof(AppointmentKey_NotStartedOrInactive_Accepted)}{notStarted}",
            a =>
            {
                if (notStarted) a.Start = DateTime.UtcNow.AddDays(1);
                if (inactive) a.Active = false;
            });

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.AppointmentService, appointment.Token);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
        (await dbContext.SessionAppointments.AsNoTracking().SingleAsync()).AppointmentId.Should().Be(appointment.Id);
    }

    [Fact]
    public async Task AccessService_Clickthrough_AddsRolesToExistingSession_KeepingOthers()
    {
        // Arrange - signed in and holding an appointment
        var appointment =
            await CreateAppointment(nameof(AccessService_Clickthrough_AddsRolesToExistingSession_KeepingOthers));
        var existing = await CreateGrantedSession(
            new() { [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri] }, appointment.Id);

        // Act
        var response = await SendWithCookie(HttpMethod.Get,
            $"/access/99/{DatabaseFixture.ClickthroughService}?origin={httpClient.BaseAddress}", existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        GetCookieId(response).Should().Be(existing.CookieId, "cookie re-issued for existing session");
        var session = await dbContext.SessionUsers.AsNoTracking().Include(s => s.SessionAppointments).SingleAsync();
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.OidcRoleUri, DatabaseFixture.ClickthroughRoleUri);
        session.ProviderRoles.Keys.Should()
            .BeEquivalentTo([dbFixture.OidcRoleProviderId, dbFixture.ClickthroughRoleProviderId]);
        session.SessionAppointments.Should().ContainSingle().Which.AppointmentId.Should().Be(appointment.Id);
    }

    [Fact]
    public async Task AccessService_Clickthrough_ProbeOfCachedSession_SeesNewRoles()
    {
        // Arrange - probe caches the session, which is missing the clickthrough role
        var existing = await CreateGrantedSession(
            new() { [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri] });
        var probePath =
            $"/probe_internal/99/2/foo?roles={Uri.EscapeDataString(DatabaseFixture.ClickthroughRoleUri)}";
        (await Probe(probePath, existing.AccessToken)).Status.Should().Be(401);

        // Act
        var response = await SendWithCookie(HttpMethod.Get,
            $"/access/99/{DatabaseFixture.ClickthroughService}?origin={httpClient.BaseAddress}", existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Probe(probePath, existing.AccessToken)).Status.Should().Be(200, "cached session is invalidated");
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_ReplacesOnlyOidcRolesOfExistingSession()
    {
        // Arrange - previous user's oidc roles, plus clickthrough and an appointment
        var appointment =
            await CreateAppointment(nameof(AccessService_OAuth2Callback_ReplacesOnlyOidcRolesOfExistingSession));
        var existing = await CreateGrantedSession(new()
        {
            [dbFixture.OidcRoleProviderId] = ["http://dlcs.test/99/previous-user"],
            [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri],
        }, appointment.Id);
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = httpClient.BaseAddress!.ToString()
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_ReplacesOnlyOidcRolesOfExistingSession);
        A.CallTo(() =>
                AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                    A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });

        // Act
        var response = await SendWithCookie(HttpMethod.Get,
            $"/access/99/oidc/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}",
            existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        GetCookieId(response).Should().Be(existing.CookieId);
        var session = await dbContext.SessionUsers.AsNoTracking().Include(s => s.SessionAppointments)
            .SingleAsync(s => s.Id == existing.Id);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.OidcRoleUri, DatabaseFixture.ClickthroughRoleUri);
        session.ProviderRoles[dbFixture.OidcRoleProviderId].Should().BeEquivalentTo(DatabaseFixture.OidcRoleUri);
        session.SessionAppointments.Should().ContainSingle();
    }

    [Fact]
    public async Task SignificantGesture_AddsRolesToExistingSession()
    {
        // Arrange
        var existing = await CreateGrantedSession(
            new() { [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri] });
        var token = CreateToken(ExpiringToken.GenerateNewToken(DateTime.UtcNow.AddHours(1)), false,
            [DatabaseFixture.ClickthroughRoleUri]);
        token.Origin = existing.Origin;
        token.RoleProviderId = dbFixture.ClickthroughRoleProviderId;
        await dbContext.RoleProvisionTokens.AddAsync(token);
        await dbContext.SaveChangesAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/access/99/gesture")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("singleUseToken", token.Id)])
        };
        request.Headers.Add("Cookie", $"dlcs-auth2-99=id={existing.CookieId};");

        // Act
        var response = await httpClient.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync();
        session.Id.Should().Be(existing.Id);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.OidcRoleUri, DatabaseFixture.ClickthroughRoleUri);
    }

    [Fact]
    public async Task Logout_RemovesOnlyServiceProvidersRoles_KeepingRolesGrantedByOthers()
    {
        // Arrange - clickthrough role granted by both oidc and clickthrough
        var existing = await CreateGrantedSession(new()
        {
            [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri, DatabaseFixture.ClickthroughRoleUri],
            [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri],
        });

        // Act
        var response = await SendWithCookie(HttpMethod.Get, $"/access/99/{DatabaseFixture.OidcService}/logout",
            existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Should().NotContainKey("Set-Cookie", "session still has roles");
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync();
        session.Expires.Should().BeAfter(DateTime.UtcNow);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.ClickthroughRoleUri);
        session.ProviderRoles.Keys.Should().BeEquivalentTo([dbFixture.ClickthroughRoleProviderId]);
    }

    [Fact]
    public async Task Logout_Appointment_RemovesSessionAppointments_KeepingRolesAndAppointment()
    {
        // Arrange
        var appointment =
            await CreateAppointment(nameof(Logout_Appointment_RemovesSessionAppointments_KeepingRolesAndAppointment));
        var existing = await CreateGrantedSession(
            new() { [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri] }, appointment.Id);

        // Act
        var response = await SendWithCookie(HttpMethod.Get,
            $"/access/99/{DatabaseFixture.AppointmentService}/logout", existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await dbContext.SessionAppointments.AnyAsync()).Should().BeFalse();
        (await dbContext.Appointments.AnyAsync(a => a.Id == appointment.Id)).Should().BeTrue("key can be reused");
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync();
        session.Expires.Should().BeAfter(DateTime.UtcNow);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.ClickthroughRoleUri);
    }

    [Fact]
    public async Task Logout_CombinedService_RemovesEveryProvidersGrants_KeepingOthers()
    {
        // Arrange - signed in + appointment (both offered by the combined service), clickthrough (not offered)
        var appointment =
            await CreateAppointment(nameof(Logout_CombinedService_RemovesEveryProvidersGrants_KeepingOthers));
        var existing = await CreateGrantedSession(new()
        {
            [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri],
            [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri],
        }, appointment.Id);

        // Act
        var response = await SendWithCookie(HttpMethod.Get,
            $"/access/99/{DatabaseFixture.CombinedService}/logout", existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var session = await dbContext.SessionUsers.AsNoTracking().Include(s => s.SessionAppointments).SingleAsync();
        session.Expires.Should().BeAfter(DateTime.UtcNow);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.ClickthroughRoleUri);
        session.ProviderRoles.Keys.Should().BeEquivalentTo([dbFixture.ClickthroughRoleProviderId]);
        session.SessionAppointments.Should().BeEmpty();
    }

    [Fact]
    public async Task Logout_ExpiresSession_AndCookie_IfNothingLeft()
    {
        // Arrange
        var existing = await CreateGrantedSession(
            new() { [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri] });

        // Act
        var response = await SendWithCookie(HttpMethod.Get,
            $"/access/99/{DatabaseFixture.ClickthroughService}/logout", existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Should().ContainKey("Set-Cookie");
        (await dbContext.SessionUsers.AsNoTracking().SingleAsync()).Expires.Should().BeBefore(DateTime.UtcNow);
    }

    [Fact]
    public async Task Logout_KeepsSession_IfOtherProvidersAppointmentLeft()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(Logout_KeepsSession_IfOtherProvidersAppointmentLeft));
        var existing = await CreateGrantedSession(
            new() { [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri] }, appointment.Id);

        // Act
        await SendWithCookie(HttpMethod.Get, $"/access/99/{DatabaseFixture.ClickthroughService}/logout",
            existing.CookieId);

        // Assert
        var session = await dbContext.SessionUsers.AsNoTracking().Include(s => s.SessionAppointments).SingleAsync();
        session.Expires.Should().BeAfter(DateTime.UtcNow);
        session.Roles.Should().BeEmpty();
        session.SessionAppointments.Should().ContainSingle();
    }

    private async Task<SessionUser> CreateGrantedSession(Dictionary<Guid, List<string>> providerRoles,
        Guid? appointmentId = null, int customer = DatabaseFixture.Customer)
    {
        var session = await CreateSession([], appointmentId, customer: customer);
        await using var context = dbFixture.CreateNewAuthServiceContext();
        var tracked = await context.SessionUsers.SingleAsync(s => s.Id == session.Id);
        foreach (var (providerId, roles) in providerRoles) tracked.SetProviderRoles(providerId, roles);
        await context.SaveChangesAsync();
        return tracked;
    }

    private async Task<AuthProbeResult2> Probe(string path, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Authorization", $"Bearer {accessToken}");
        var response = await httpClient.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeResult2>();
    }

    [Fact]
    public async Task AccessService_Steps_ClickthroughStepShowsTermsOfItsOwnService()
    {
        // Arrange
        await AddClickthroughAndOidc(9403);

        // Act
        var response = await httpClient.GetAsync($"/access/9403/click-and-oidc?origin={httpClient.BaseAddress}");

        // Assert - steps ordered by provider name
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        var steps = document.QuerySelectorAll("ol>li").ToList();
        steps.Should().HaveCount(2);
        steps[0].QuerySelectorAll("div.terms").Select(p => p.TextContent).Should()
            .Equal("Terms heading", "Agree to these terms & conditions");
        steps[0].QuerySelector("div.terms b")!.TextContent.Should().Be("these");
        steps[0].QuerySelector("a")!.TextContent.Should().Be("Accept and open");
        steps[1].QuerySelector("a")!.TextContent.Should().Be(RoleProviderService.DefaultSignInLabel);
    }

    [Fact]
    public async Task AccessService_Steps_ClickthroughTerms_KeepLinks_AndRemoveUnsafeMarkup()
    {
        // Arrange - shaped like a production note: lists aren't in the IIIF subset, so only their text is kept
        const int customer = 9409;
        await AddClickthroughAndOidc(customer, note:
            "<span>Content may: <ul><li>be upsetting</li><li>be explicit</li></ul>See our " +
            "<a href=\"https://example.org/policy.pdf\" onclick=\"alert(1)\">Access Policy</a>." +
            "<script>alert(2)</script><a href=\"javascript:alert(3)\">x</a></span>");

        // Act
        var response = await httpClient.GetAsync($"/access/{customer}/click-and-oidc?origin={httpClient.BaseAddress}");

        // Assert
        var html = await response.Content.ReadAsStringAsync();
        var note = new HtmlParser().ParseDocument(html).QuerySelectorAll("div.terms")[1];
        note.TextContent.Should().Contain("be upsetting be explicit");
        var link = note.QuerySelector("a[href='https://example.org/policy.pdf']");
        link!.TextContent.Should().Be("Access Policy");
        link.HasAttribute("onclick").Should().BeFalse();
        note.QuerySelector("script").Should().BeNull();
        note.QuerySelectorAll("a").Should().OnlyContain(a => a.GetAttribute("href") != "javascript:alert(3)");
        html.Should().NotContain("onclick").And.NotContain("javascript:").And.NotContain("<script");
    }

    [Fact]
    public async Task AccessService_Steps_ClickthroughTerms_PlainTextIsSanitisedToo()
    {
        // Arrange - not wrapped in a tag, so would bypass the sanitiser with its default options
        const int customer = 9410;
        await AddClickthroughAndOidc(customer, note: "Terms apply <img src=x onerror=alert(1)> & more");

        // Act
        var response = await httpClient.GetAsync($"/access/{customer}/click-and-oidc?origin={httpClient.BaseAddress}");

        // Assert
        var html = await response.Content.ReadAsStringAsync();
        html.Should().NotContain("onerror");
        new HtmlParser().ParseDocument(html).QuerySelectorAll("div.terms")[1].TextContent.Should()
            .Contain("Terms apply").And.Contain("& more");
    }

    [Fact]
    public async Task AccessService_Steps_ClickthroughStep_GrantsRoles_AndReturnsToSteps()
    {
        // Arrange
        var (clickthroughId, _) = await AddClickthroughAndOidc(9404);

        // Act
        var response =
            await httpClient.GetAsync($"/access/9404/click-and-oidc/click?origin={httpClient.BaseAddress}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.AbsolutePath.Should().Be("/auth/v2/access/9404/click-and-oidc");
        response.Headers.Should().ContainKey("Set-Cookie");
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync(su => su.Customer == 9404);
        session.ProviderRoles[clickthroughId].Should().Equal("http://dlcs.test/9404/click");
    }

    [Fact]
    public async Task AccessService_Steps_ClickthroughStep_ReturnsToSteps_AfterSignificantGesture()
    {
        // Arrange - origin not on a controlled domain, so the step needs a significant gesture
        const int customer = 9408;
        var (clickthroughId, _) = await AddClickthroughAndOidc(customer);
        var gesturePage = await httpClient.GetAsync($"/access/{customer}/click-and-oidc/click?origin=http://whatever.here");
        var document = new HtmlParser().ParseDocument(await gesturePage.Content.ReadAsStreamAsync());
        var singleUseToken = ((IHtmlInputElement)document.QuerySelector("form>#SingleUseToken")!).Value;

        // Act
        var response = await httpClient.PostAsync($"/access/{customer}/gesture",
            new FormUrlEncodedContent([new KeyValuePair<string, string>("singleUseToken", singleUseToken)]));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.PathAndQuery.Should()
            .Be($"/auth/v2/access/{customer}/click-and-oidc?origin=http%3A%2F%2Fwhatever.here%2F");
        response.Headers.Should().ContainKey("Set-Cookie");
        var session = await dbContext.SessionUsers.AsNoTracking().SingleAsync(su => su.Customer == customer);
        session.ProviderRoles[clickthroughId].Should().Equal($"http://dlcs.test/{customer}/click");

        // the steps page it returns to shows the clickthrough step done (test host has no /auth/v2 path base)
        var steps = await SendWithCookie(HttpMethod.Get,
            response.Headers.Location.PathAndQuery.Replace("/auth/v2", ""), session.CookieId, customer);
        var stepsDocument = new HtmlParser().ParseDocument(await steps.Content.ReadAsStreamAsync());
        stepsDocument.QuerySelectorAll("ol>li.done").Should().ContainSingle();
    }

    [Fact]
    public async Task SignificantGesture_ClosesWindow_IfTokenServiceHasOneProvider()
    {
        // Arrange - a single-provider service records itself on the token too
        var gesturePage = await httpClient.GetAsync("/access/99/clickthrough?origin=http://whatever.here");
        var document = new HtmlParser().ParseDocument(await gesturePage.Content.ReadAsStreamAsync());
        var singleUseToken = ((IHtmlInputElement)document.QuerySelector("form>#SingleUseToken")!).Value;
        (await dbContext.RoleProvisionTokens.AsNoTracking().SingleAsync(t => t.Id == singleUseToken))
            .AccessServiceId.Should().Be(dbFixture.ClickthroughAccessId);

        // Act
        var response = await httpClient.PostAsync("/access/99/gesture",
            new FormUrlEncodedContent([new KeyValuePair<string, string>("singleUseToken", singleUseToken)]));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Should().ContainKey("Set-Cookie");
        await AssertCloseWindow(response);
    }

    [Fact]
    public async Task SignificantGesture_ClosesWindow_IfTokenServiceNotFound()
    {
        // Arrange - e.g. the service was deleted after the gesture page rendered
        var token = CreateToken(ExpiringToken.GenerateNewToken(DateTime.UtcNow.AddHours(1)), false,
            [DatabaseFixture.ClickthroughRoleUri]);
        token.RoleProviderId = dbFixture.ClickthroughRoleProviderId;
        token.AccessServiceId = Guid.NewGuid();
        await dbContext.RoleProvisionTokens.AddAsync(token);
        await dbContext.SaveChangesAsync();

        // Act
        var response = await httpClient.PostAsync("/access/99/gesture",
            new FormUrlEncodedContent([new KeyValuePair<string, string>("singleUseToken", token.Id)]));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Should().ContainKey("Set-Cookie");
        await AssertCloseWindow(response);
    }

    [Fact]
    public async Task AccessService_Steps_ClosesWindow_IfClickthroughAndSignInDone()
    {
        // Arrange
        var (clickthroughId, oidcId) = await AddClickthroughAndOidc(9405);
        var session = await CreateGrantedSession(new()
        {
            [clickthroughId] = ["http://dlcs.test/9405/click"], [oidcId] = ["http://dlcs.test/9405/oidc"]
        }, customer: 9405);

        // Act
        var response = await SendWithCookie(HttpMethod.Get,
            $"/access/9405/click-and-oidc?origin={httpClient.BaseAddress}", session.CookieId, 9405);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
    }

    [Fact]
    public async Task AccessService_Steps_Rendered_IfOnlyOneProviderConfiguredForHost()
    {
        // Arrange - oidc configured only for another host, so opening clickthrough directly would loop back to itself
        const int customer = 9406;
        await AddClickthroughAndOidc(customer, oidcHost: "other.host");

        // Act
        var response = await httpClient.GetAsync($"/access/{customer}/click-and-oidc?origin={httpClient.BaseAddress}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.QuerySelectorAll("ol>li").Should().ContainSingle();
    }

    [Fact]
    public async Task Logout_UsesDatabase_IfServiceNotInCache()
    {
        // Arrange - customer's services cached before "late" is added, e.g. created on another instance
        const int customer = 9407;
        var (clickthroughId, oidcId) = await AddClickthroughAndOidc(customer);
        await httpClient.GetAsync($"/access/{customer}/click/logout");
        await dbContext.AccessServices.AddAsync(new AccessService
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "late", Profile = AccessServiceProfiles.Active,
            RoleProviders = await dbContext.RoleProviders.Where(p => p.Customer == customer).ToListAsync()
        });
        await dbContext.SaveChangesAsync();
        var session = await CreateGrantedSession(new()
        {
            [clickthroughId] = [$"http://dlcs.test/{customer}/click"], [oidcId] = [$"http://dlcs.test/{customer}/oidc"]
        }, customer: customer);

        // Act
        var response = await SendWithCookie(HttpMethod.Get, $"/access/{customer}/late/logout", session.CookieId,
            customer);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await dbContext.SessionUsers.AsNoTracking().SingleAsync(su => su.Id == session.Id))
            .Expires.Should().BeBefore(DateTime.UtcNow, "every provider's grants removed");
    }

    /// <summary>
    /// Clickthrough "click" with its own service carrying the terms, Oidc "oidc", and service "click-and-oidc"
    /// offering both. Customer specific to the test as records are cached
    /// </summary>
    private async Task<(Guid ClickthroughId, Guid OidcId)> AddClickthroughAndOidc(int customer,
        string oidcHost = RoleProviderConfiguration.DefaultKey,
        string note = "<p>Agree to <b>these</b> terms &amp; conditions</p>")
    {
        var clickthrough = new RoleProvider
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "click",
            Configuration = new RoleProviderConfiguration
            {
                [RoleProviderConfiguration.DefaultKey] = new ClickthroughConfiguration
                    { Config = RoleProviderType.Clickthrough, GestureMessage = "Not shown, the service has terms" }
            }
        };
        var oidc = new RoleProvider
        {
            Id = Guid.NewGuid(), Customer = customer, Name = "oidc",
            Configuration = new RoleProviderConfiguration
            {
                [oidcHost] = new OidcConfiguration { Config = RoleProviderType.Oidc }
            }
        };
        await dbContext.AccessServices.AddRangeAsync(
            new AccessService
            {
                Id = Guid.NewGuid(), Customer = customer, Name = "click", Profile = AccessServiceProfiles.Active,
                Heading = new LanguageMap("en", "Terms heading"),
                Note = new LanguageMap("en", note),
                ConfirmLabel = new LanguageMap("en", "Accept and open"),
                RoleProviders = [clickthrough]
            },
            new AccessService
            {
                Id = Guid.NewGuid(), Customer = customer, Name = "click-and-oidc",
                Profile = AccessServiceProfiles.Active, RoleProviders = [clickthrough, oidc]
            });
        await dbContext.Roles.AddRangeAsync(
            new Role { Id = $"http://dlcs.test/{customer}/click", Customer = customer, Name = "click", RoleProviderId = clickthrough.Id },
            new Role { Id = $"http://dlcs.test/{customer}/oidc", Customer = customer, Name = "oidc", RoleProviderId = oidc.Id });
        await dbContext.SaveChangesAsync();
        return (clickthrough.Id, oidc.Id);
    }

    [Fact]
    public async Task AccessService_ServiceCreatedByServicesDescription_RendersSteps()
    {
        // Arrange - an AND entry no service offers creates one
        var services = await httpClient.GetAsync(
            $"services/99/2/asset?roles={DatabaseFixture.AppointmentRoleUri}%2B{DatabaseFixture.OidcRoleUri}%2B{DatabaseFixture.ClickthroughRoleUri}");
        services.StatusCode.Should().Be(HttpStatusCode.OK);
        var created = await dbContext.AccessServices.AsNoTracking()
            .SingleAsync(s => s.Customer == 99 && s.RoleProviders.Count == 3);

        // Act
        var response = await httpClient.GetAsync($"/access/99/{created.Name}?origin={httpClient.BaseAddress}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.QuerySelector("ol").Should().NotBeNull();
    }

    [Fact]
    public async Task AccessService_Steps_RendersStepsNotDone_IfNoSession()
    {
        // Act
        var response = await httpClient.GetAsync(AllRequiredPath());

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.QuerySelector("ol").Should().NotBeNull("steps, not a choice");
        document.QuerySelectorAll("li.done").Should().BeEmpty();
        document.QuerySelectorAll("a").Cast<IHtmlAnchorElement>().Select(a => new Uri(a.Href).AbsolutePath)
            .Should().BeEquivalentTo(
                $"/auth/v2/access/99/{DatabaseFixture.CombinedService}/{DatabaseFixture.OidcService}",
                $"/auth/v2/access/99/{DatabaseFixture.CombinedService}/{DatabaseFixture.AppointmentService}");
    }

    [Fact]
    public async Task AccessService_Steps_MarksStepDone_IfSessionHasProviderRole()
    {
        // Arrange
        var session = await CreateGrantedSession(
            new() { [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri] });

        // Act
        var response = await SendWithCookie(HttpMethod.Get, AllRequiredPath(), session.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.QuerySelectorAll("li.done").Should().ContainSingle();
        document.QuerySelectorAll("a").Cast<IHtmlAnchorElement>().Should().ContainSingle()
            .Which.Href.Should().Contain($"/{DatabaseFixture.CombinedService}/{DatabaseFixture.AppointmentService}");
    }

    [Fact]
    public async Task AccessService_Steps_ClosesWindow_IfEveryStepDone()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AccessService_Steps_ClosesWindow_IfEveryStepDone));
        var session = await CreateGrantedSession(
            new() { [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri] }, appointment.Id);

        // Act
        var response = await SendWithCookie(HttpMethod.Get, AllRequiredPath(), session.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCloseWindow(response);
    }

    [Fact]
    public async Task AppointmentKey_Steps_RedirectsToSteps()
    {
        // Arrange
        var appointment = await CreateAppointment(nameof(AppointmentKey_Steps_RedirectsToSteps));

        // Act
        var response = await PostAppointmentKey(DatabaseFixture.CombinedService, appointment.Token);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var location = response.Headers.Location!;
        location.AbsolutePath.Should().Be($"/auth/v2/access/99/{DatabaseFixture.CombinedService}", "returns to steps");
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query)["origin"].ToString()
            .Should().Be(httpClient.BaseAddress!.ToString());
        (await dbContext.SessionAppointments.AsNoTracking().SingleAsync()).AppointmentId.Should().Be(appointment.Id);
    }

    [Fact]
    public async Task AccessService_OAuth2Callback_Steps_RedirectsToSteps_KeepingSession()
    {
        // Arrange - appointment entered first, then signed in
        var appointment =
            await CreateAppointment(nameof(AccessService_OAuth2Callback_Steps_RedirectsToSteps_KeepingSession));
        var existing = await CreateSession([], appointment.Id);
        var stateToken = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(DateTime.UtcNow), Customer = 99, Used = false,
            Origin = httpClient.BaseAddress!.ToString(), RoleProviderId = dbFixture.OidcRoleProviderId
        };
        await dbContext.RoleProvisionTokens.AddAsync(stateToken);
        await dbContext.SaveChangesAsync();
        const string code = nameof(AccessService_OAuth2Callback_Steps_RedirectsToSteps_KeepingSession);
        A.CallTo(() =>
                AuthClient.GetDlcsRolesForCode(A<OidcConfiguration>._, A<Uri>._, code,
                    A<CancellationToken>._))
            .Returns(new List<string> { DatabaseFixture.OidcRoleUri });

        // Act
        var response = await SendWithCookie(HttpMethod.Get, 
            $"/access/99/{DatabaseFixture.CombinedService}/oauth2/callback?state={Uri.EscapeDataString(stateToken.Id)}&code={code}",
            existing.CookieId);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.AbsolutePath.Should().Be($"/auth/v2/access/99/{DatabaseFixture.CombinedService}");
        var session = await dbContext.SessionUsers.AsNoTracking().Include(s => s.SessionAppointments)
            .SingleAsync(su => su.CookieId == existing.CookieId);
        session.Roles.Should().BeEquivalentTo(DatabaseFixture.OidcRoleUri);
        session.SessionAppointments.Should().ContainSingle().Which.AppointmentId.Should().Be(appointment.Id);
    }

    private string AllRequiredPath() =>
        $"/access/99/{DatabaseFixture.CombinedService}?origin={httpClient.BaseAddress}";

    private Task<HttpResponseMessage> SendWithCookie(HttpMethod method, string path, string cookieId,
        int customer = DatabaseFixture.Customer)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"dlcs-auth2-{customer}=id={cookieId};");
        return httpClient.SendAsync(request);
    }

    private Task<HttpResponseMessage> PostAppointmentKey(string accessService, string key, string? cookieId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/access/99/{accessService}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["appointmentKey"] = key,
                ["origin"] = httpClient.BaseAddress!.ToString(),
            })
        };
        if (cookieId != null) request.Headers.Add("Cookie", $"dlcs-auth2-99=id={cookieId};");
        return httpClient.SendAsync(request);
    }

    private async Task<Appointment> CreateAppointment(string token, Action<Appointment>? configure = null)
    {
        var appointment = new Appointment
        {
            Id = Guid.NewGuid(),
            Customer = DatabaseFixture.Customer,
            RoleProviderId = dbFixture.AppointmentRoleProviderId,
            Token = token,
            Roles = [DatabaseFixture.AppointmentRoleUri],
            Start = DateTime.UtcNow.AddHours(-1),
            End = DateTime.UtcNow.AddHours(1),
            Active = true,
        };
        configure?.Invoke(appointment);
        await using var context = dbFixture.CreateNewAuthServiceContext();
        context.Appointments.Add(appointment);
        await context.SaveChangesAsync();
        return appointment;
    }

    private async Task<SessionUser> CreateSession(List<string> roles, Guid? appointmentId = null,
        DateTime? expires = null, int customer = DatabaseFixture.Customer)
    {
        var session = new SessionUser
        {
            Id = Guid.NewGuid(),
            Customer = customer,
            CookieId = Guid.NewGuid().ToString(),
            AccessToken = Guid.NewGuid().ToString("N"),
            Origin = httpClient.BaseAddress!.ToString(),
            Roles = roles,
            Expires = expires ?? DateTime.UtcNow.AddHours(1),
            LastChecked = DateTime.UtcNow,
        };
        if (appointmentId.HasValue)
            session.SessionAppointments.Add(new SessionAppointment { AppointmentId = appointmentId.Value });
        await using var context = dbFixture.CreateNewAuthServiceContext();
        context.SessionUsers.Add(session);
        await context.SaveChangesAsync();
        return session;
    }

    private static string GetCookieId(HttpResponseMessage response)
    {
        var cookie = response.Headers.Single(header => header.Key == "Set-Cookie").Value.First();
        var toRemoveLength = "dlcs-auth2-99id%3D".Length;
        return cookie.Substring(toRemoveLength + 1, cookie.IndexOf(';') - toRemoveLength - 1);
    }

    private static async Task AssertCloseWindow(HttpResponseMessage response)
        => AssertCloseWindow(new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync()));

    private static void AssertCloseWindow(IHtmlDocument document)
    {
        document.QuerySelector("form").Should().BeNull();
        (document.QuerySelector("p:nth-child(2)") as IHtmlParagraphElement)!.TextContent
            .Should().Be("This window should close automatically...");
        document.QuerySelector("button#close-window").Should().NotBeNull("fallback if window.close() is blocked");
    }

    private async Task AssertFormWithError(HttpResponseMessage response, string error)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Should().NotContainKey("Set-Cookie");
        var document = new HtmlParser().ParseDocument(await response.Content.ReadAsStreamAsync());
        document.QuerySelector(".error")!.TextContent.Should().Be(error);
        document.QuerySelector("form").Should().NotBeNull();
        (await dbContext.SessionUsers.AnyAsync()).Should().BeFalse();
    }
}
