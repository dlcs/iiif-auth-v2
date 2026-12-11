using System.Net;
using IIIF.Auth.V2;
using IIIF.Serialisation;
using IIIFAuth2.API.Tests.TestingInfrastructure;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using IIIFAuth2.Tests.Common;

namespace IIIFAuth2.API.Tests.Integration;

/// <summary>
/// Probe and verify-access with role entries (AND within an entry, OR across entries). Sessions hold role "foo"
/// </summary>
[Trait("Category", "Integration")]
[Collection(DatabaseCollection.CollectionName)]
public class RoleCombinationTests : IClassFixture<AuthWebApplicationFactory>
{
    private const string InRange = "10.0.0.5";
    private const string OutOfRange = "10.0.1.5";
    private static readonly string IpRole = Uri.EscapeDataString(DatabaseFixture.IpRestrictionRoleUri);
    private static readonly string AppointmentRole = Uri.EscapeDataString(DatabaseFixture.AppointmentRoleUri);
    private static readonly string ClickthroughRole = Uri.EscapeDataString(DatabaseFixture.ClickthroughRoleUri);
    private static readonly string OidcRole = Uri.EscapeDataString(DatabaseFixture.OidcRoleUri);
    private static readonly string IpAndFoo = $"{IpRole}%2Bfoo";
    private static readonly string IpAndAppointment = $"{IpRole}%2B{AppointmentRole}";
    private readonly HttpClient httpClient;
    private readonly DatabaseFixture dbFixture;

    public RoleCombinationTests(AuthWebApplicationFactory factory, DatabaseFixture dbFixture)
    {
        this.dbFixture = dbFixture;
        httpClient = factory.WithConnectionString(dbFixture.ConnectionString).CreateClient();
        dbFixture.CleanUp();
    }

    [Fact]
    public async Task IpAndSessionRole_200_IfInRange_AndSessionHasRole()
    {
        var token = await AddSession(nameof(IpAndSessionRole_200_IfInRange_AndSessionHasRole));

        var result = await Probe(IpAndFoo, token, InRange);

        result.Status.Should().Be(200);
    }

    [Fact]
    public async Task IpAndSessionRole_200_IfUnencodedPlus()
    {
        var token = await AddSession(nameof(IpAndSessionRole_200_IfUnencodedPlus));

        // "+" in query string decodes to a space, which is also treated as AND
        var result = await Probe($"{IpRole}+foo", token, InRange);

        result.Status.Should().Be(200);
    }

    [Fact]
    public async Task IpAndSessionRole_401_IfInRange_NoToken()
    {
        var result = await Probe(IpAndFoo, null, InRange);

        result.Status.Should().Be(401);
        result.Heading["en"].Should().ContainSingle(s => s == "Missing credentials");
    }

    [Fact]
    public async Task IpAndSessionRole_403Location_IfOutOfRange_WithSession()
    {
        var token = await AddSession(nameof(IpAndSessionRole_403Location_IfOutOfRange_WithSession));

        var result = await Probe(IpAndFoo, token, OutOfRange);

        AssertLocation(result);
    }

    [Fact]
    public async Task IpAndSessionRole_403Location_IfOutOfRange_NoToken()
    {
        // No session needed, the entry can't be met from this location
        var result = await Probe(IpAndFoo, null, OutOfRange);

        AssertLocation(result);
    }

    [Fact]
    public async Task IpAndSessionRole_403Forbidden_IfInRange_SessionLacksRole()
    {
        var token = await AddSession(nameof(IpAndSessionRole_403Forbidden_IfInRange_SessionLacksRole));

        var result = await Probe($"{IpRole}%2Bbar", token, InRange);

        result.Status.Should().Be(403);
        result.Heading["en"].Should().ContainSingle(s => s == "Forbidden");
    }

    [Fact]
    public async Task IpAndAppointment_200_IfInRange_WithAppointment()
    {
        var token = await AddSession(nameof(IpAndAppointment_200_IfInRange_WithAppointment), _ => { });

        var result = await Probe(IpAndAppointment, token, InRange);

        result.Status.Should().Be(200);
    }

    [Fact]
    public async Task IpAndAppointment_403Location_IfOutOfRange_WithAppointment()
    {
        var token = await AddSession(nameof(IpAndAppointment_403Location_IfOutOfRange_WithAppointment), _ => { });

        var result = await Probe(IpAndAppointment, token, OutOfRange);

        AssertLocation(result);
    }

    [Fact]
    public async Task IpAndAppointment_401AppointmentRequired_IfInRange_SessionWithoutAppointment()
    {
        var token = await AddSession(nameof(IpAndAppointment_401AppointmentRequired_IfInRange_SessionWithoutAppointment));

        var result = await Probe(IpAndAppointment, token, InRange);

        result.Status.Should().Be(401);
        result.Heading["en"].Should().ContainSingle(s => s == "Appointment required");
    }

    [Fact]
    public async Task IpAndAppointment_401WithAppointmentNote_IfInRange_NoToken()
    {
        var result = await Probe(IpAndAppointment, null, InRange);

        result.Status.Should().Be(401);
        result.Note["en"].Should()
            .ContainSingle(s => s == "Authorising credentials not found, or enter your appointment key");
    }

    [Fact]
    public async Task IpAndAppointment_403NotMatched_IfInRange_AssetNotInAppointment()
    {
        var token = await AddSession(nameof(IpAndAppointment_403NotMatched_IfInRange_AssetNotInAppointment),
            a => a.AssetPatterns = new AssetPatterns { Space = [3] });

        var result = await Probe(IpAndAppointment, token, InRange);

        result.Status.Should().Be(403);
        result.Heading["en"].Should().ContainSingle(s => s == "Not part of your appointment");
    }

    [Theory]
    [InlineData(InRange)]
    [InlineData(OutOfRange)]
    public async Task SessionRoleOrIpAndAppointment_200_IfSessionHasRole_RegardlessOfIp(string clientIp)
    {
        var token = await AddSession(
            $"{nameof(SessionRoleOrIpAndAppointment_200_IfSessionHasRole_RegardlessOfIp)}{clientIp}");

        var result = await Probe($"foo,{IpAndAppointment}", token, clientIp);

        result.Status.Should().Be(200);
    }

    [Fact]
    public async Task ClosestEntryReported_IfAllEntriesBlocked()
    {
        // ip+appointment has a met appointment, so is closer than "bar" which the session lacks
        var token = await AddSession(nameof(ClosestEntryReported_IfAllEntriesBlocked), _ => { });

        var result = await Probe($"bar,{IpAndAppointment}", token, OutOfRange);

        AssertLocation(result);
    }

    [Fact]
    public async Task InconsistentEntries_BehaveAsSmallestEntry()
    {
        var token = await AddSession(nameof(InconsistentEntries_BehaveAsSmallestEntry));

        (await Probe("foo%2Bbar,foo", token, OutOfRange)).Status.Should().Be(200);
        (await Probe("bar%2Bfoo,bar", token, OutOfRange)).Status.Should().Be(403);
    }

    [Theory]
    [InlineData(",,")]
    [InlineData("%2B")]
    [InlineData("%20")]
    [InlineData("+,")]
    public async Task Get_400_IfNoRoleEntries(string roles)
    {
        var result = await Probe(roles, null, InRange);
        var verifyResponse = await httpClient.GetAsync($"verifyaccess/99/2/foo?roles={roles}");

        result.Status.Should().Be(400);
        verifyResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(InRange, HttpStatusCode.OK)]
    [InlineData(OutOfRange, HttpStatusCode.Forbidden)]
    public async Task VerifyAccess_EvaluatesEntries(string clientIp, HttpStatusCode expected)
    {
        var cookieId = await AddSession($"{nameof(VerifyAccess_EvaluatesEntries)}{clientIp}");
        var request = new HttpRequestMessage(HttpMethod.Get, $"verifyaccess/99/2/foo?roles={IpAndFoo}");
        request.Headers.Add("Cookie", $"dlcs-auth2-99=id={cookieId};");
        request.Headers.Add("X-Forwarded-For", clientIp);

        var response = await httpClient.SendAsync(request);

        response.StatusCode.Should().Be(expected);
    }

    [Theory]
    [InlineData("[[\"bar\"],[\"{ip}\",\"foo\"]]", InRange, 200)] // nested entries
    [InlineData("[[\"bar\"],[\"{ip}\",\"foo\"]]", OutOfRange, 403)]
    [InlineData("[\"bar\",\"foo\"]", OutOfRange, 200)] // legacy flat array, OR
    [InlineData("[\"bar\",[\"{ip}\",\"foo\"]]", InRange, 200)] // mixed
    [InlineData("[\"{ip}+foo\"]", InRange, 200)] // string element containing +
    [InlineData("[\"{ip}+foo\"]", OutOfRange, 403)]
    [InlineData("[[\" foo \",\"\"]]", OutOfRange, 200)] // trimmed, empties dropped
    public async Task Post_EvaluatesEntries(string roles, string clientIp, int expected)
    {
        var token = await AddSession($"{nameof(Post_EvaluatesEntries)}{Guid.NewGuid()}");
        var body = $"{{\"roles\":{roles.Replace("{ip}", DatabaseFixture.IpRestrictionRoleUri)}}}";

        var result = await PostProbe(body, token, clientIp);
        var verifyResponse = await Post("verifyaccess/99/2/foo", body, clientIp, cookieId: token);

        result.Status.Should().Be(expected);
        ((int)verifyResponse.StatusCode).Should().Be(expected);
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("[[1]]")]
    [InlineData("[[[\"foo\"]]]")]
    [InlineData("[{}]")]
    [InlineData("{}")]
    [InlineData("[[],[\" \"]]")]
    public async Task Post_400_IfRolesInvalid(string roles)
    {
        var body = $"{{\"roles\":{roles}}}";

        var result = await PostProbe(body, null, InRange);
        var verifyResponse = await Post("verifyaccess/99/2/foo", body, InRange);

        result.Status.Should().Be(400);
        verifyResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static void AssertLocation(AuthProbeResult2 result)
    {
        result.Status.Should().Be(403);
        result.Heading["en"].Should().ContainSingle(s => s == "Not available at your location");
        result.Note["en"].Should().ContainSingle(s => s == "Only available in the Research Centre");
    }

    [Fact]
    public async Task SessionWithClickthroughGrant_401_SignIn_IfEntryAlsoNeedsOidc()
    {
        var token = await AddGrantedSession(nameof(SessionWithClickthroughGrant_401_SignIn_IfEntryAlsoNeedsOidc),
            new() { [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri] });

        var result = await Probe($"{ClickthroughRole}%2B{OidcRole}", token, OutOfRange);

        result.Status.Should().Be(401, "oidc provider has granted nothing yet, so signing in may grant the role");
        result.Heading["en"].Should().ContainSingle(s => s == "Additional access required");
        result.Note["en"].Should().ContainSingle(s => s == "Sign in");
    }

    [Fact]
    public async Task SessionWithBothGrants_200_IfEntryNeedsClickthroughAndOidc()
    {
        var token = await AddGrantedSession(nameof(SessionWithBothGrants_200_IfEntryNeedsClickthroughAndOidc),
            new()
            {
                [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri],
                [dbFixture.OidcRoleProviderId] = [DatabaseFixture.OidcRoleUri],
            });

        (await Probe($"{ClickthroughRole}%2B{OidcRole}", token, OutOfRange)).Status.Should().Be(200);
    }

    [Fact]
    public async Task SessionWithOidcGrant_403_IfOidcDidNotGrantRole()
    {
        var token = await AddGrantedSession(nameof(SessionWithOidcGrant_403_IfOidcDidNotGrantRole),
            new()
            {
                [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri],
                [dbFixture.OidcRoleProviderId] = ["http://dlcs.test/99/some-other-role"],
            });

        var result = await Probe($"{ClickthroughRole}%2B{OidcRole}", token, OutOfRange);

        result.Status.Should().Be(403, "signed in but claims didn't map to the role, signing in again won't help");
        result.Heading["en"].Should().ContainSingle(s => s == "Forbidden");
    }

    [Fact]
    public async Task SessionWithAppointmentOnly_401_AcceptTerms_IfEntryAlsoNeedsClickthrough()
    {
        var token = await AddGrantedSession(
            nameof(SessionWithAppointmentOnly_401_AcceptTerms_IfEntryAlsoNeedsClickthrough), new(),
            withAppointment: true);

        var result = await Probe($"{ClickthroughRole}%2B{AppointmentRole}", token, OutOfRange);

        result.Status.Should().Be(401, "key entered first, clickthrough can still be accepted");
        result.Note["en"].Should().ContainSingle(s => s == "Accept the terms of use");
    }

    [Fact]
    public async Task SessionWithClickthroughGrant_401_NamesEveryStep_OfClosestEntry()
    {
        var token = await AddGrantedSession(nameof(SessionWithClickthroughGrant_401_NamesEveryStep_OfClosestEntry),
            new() { [dbFixture.ClickthroughRoleProviderId] = [DatabaseFixture.ClickthroughRoleUri] });

        var result = await Probe($"{OidcRole}%2B{AppointmentRole}", token, OutOfRange);

        result.Status.Should().Be(401);
        result.Note["en"].Should().ContainSingle(s => s == "Sign in and enter your appointment key");
    }

    private async Task<AuthProbeResult2> Probe(string roles, string? accessToken, string clientIp)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"probe_internal/99/2/foo?roles={roles}");
        if (accessToken != null) request.Headers.Add("Authorization", $"Bearer {accessToken}");
        request.Headers.Add("X-Forwarded-For", clientIp);
        var response = await httpClient.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeResult2>();
    }

    private async Task<AuthProbeResult2> PostProbe(string body, string? accessToken, string clientIp)
    {
        var response = await Post("probe_internal/99/2/foo", body, clientIp, accessToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadAsStreamAsync()).FromJsonStream<AuthProbeResult2>();
    }

    private Task<HttpResponseMessage> Post(string path, string body, string clientIp, string? accessToken = null,
        string? cookieId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        };
        if (accessToken != null) request.Headers.Add("Authorization", $"Bearer {accessToken}");
        if (cookieId != null) request.Headers.Add("Cookie", $"dlcs-auth2-99=id={cookieId};");
        request.Headers.Add("X-Forwarded-For", clientIp);
        return httpClient.SendAsync(request);
    }

    /// <summary>
    /// Add a session with roles granted by role-providers, holding an appointment for the appointment role if
    /// <paramref name="withAppointment"/>. Returns the value used as both access token and cookie id
    /// </summary>
    private async Task<string> AddGrantedSession(string token, Dictionary<Guid, List<string>> providerRoles,
        bool withAppointment = false)
    {
        await AddSession(token, withAppointment ? _ => { } : null);
        await using var context = dbFixture.CreateNewAuthServiceContext();
        var session = context.SessionUsers.Single(s => s.CookieId == token);
        session.ProviderRoles = new Dictionary<Guid, List<string>>();
        foreach (var (providerId, roles) in providerRoles) session.SetProviderRoles(providerId, roles);
        if (providerRoles.Count == 0) session.Roles = [];
        await context.SaveChangesAsync();
        return token;
    }

    /// <summary>
    /// Add a session with role "foo", holding an appointment for the appointment role if configure is not null.
    /// Returns the value used as both access token and cookie id
    /// </summary>
    private async Task<string> AddSession(string token, Action<Appointment>? configure = null)
    {
        var session = new SessionUser
        {
            Id = Guid.NewGuid(),
            CookieId = token,
            AccessToken = token,
            Customer = 99,
            Created = DateTime.UtcNow,
            Roles = ["foo"],
            Expires = DateTime.UtcNow.AddMinutes(5),
            Origin = "http://irrelevant-for-this/",
        };
        if (configure != null)
        {
            var appointment = new Appointment
            {
                Id = Guid.NewGuid(),
                Customer = 99,
                RoleProviderId = dbFixture.AppointmentRoleProviderId,
                Token = token,
                Roles = [DatabaseFixture.AppointmentRoleUri],
                Start = DateTime.UtcNow.AddHours(-1),
                End = DateTime.UtcNow.AddHours(1),
                Active = true,
            };
            configure(appointment);
            session.SessionAppointments.Add(new SessionAppointment { Appointment = appointment });
        }

        await using var context = dbFixture.CreateNewAuthServiceContext();
        await context.SessionUsers.AddAsync(session);
        await context.SaveChangesAsync();
        return token;
    }
}
