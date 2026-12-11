using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;

namespace IIIFAuth2.API.Tests.Models.Domain;

public class SessionUserXTests
{
    private static readonly Guid Entra = Guid.NewGuid();
    private static readonly Guid Auth0 = Guid.NewGuid();
    private static readonly Guid Clickthrough = Guid.NewGuid();

    [Fact]
    public void SetProviderRoles_AddsProvider_RolesAreUnion()
    {
        var session = new SessionUser();

        session.SetProviderRoles(Clickthrough, ["terms"]);
        session.SetProviderRoles(Entra, ["staff", "terms"]);

        session.Roles.Should().BeEquivalentTo("terms", "staff");
        session.HasGrantFrom(Entra).Should().BeTrue();
        session.HasGrantFrom(Auth0).Should().BeFalse();
    }

    [Fact]
    public void SetProviderRoles_ReplacesOnlyThatProvidersRoles()
    {
        var session = new SessionUser();
        session.SetProviderRoles(Entra, ["staff"]);
        session.SetProviderRoles(Auth0, ["researcher"]);

        // a different user signs in with Entra
        session.SetProviderRoles(Entra, ["student"]);

        session.Roles.Should().BeEquivalentTo("student", "researcher");
    }

    [Fact]
    public void SetProviderRoles_DropsRolesOfSessionWithoutGrants()
    {
        var session = new SessionUser { Roles = ["legacy"] };

        session.SetProviderRoles(Clickthrough, ["terms"]);

        session.Roles.Should().BeEquivalentTo("terms");
    }

    [Fact]
    public void RemoveProviderRoles_KeepsRolesGrantedByAnotherProvider()
    {
        var session = new SessionUser();
        session.SetProviderRoles(Clickthrough, ["terms"]);
        session.SetProviderRoles(Entra, ["staff", "terms"]);

        session.RemoveProviderRoles([Entra]);

        session.Roles.Should().BeEquivalentTo("terms");
        session.ProviderRoles.Keys.Should().BeEquivalentTo([Clickthrough]);
    }

    [Fact]
    public void RemoveProviderRoles_LeavesNothing_IfOnlyProvider()
    {
        var session = new SessionUser();
        session.SetProviderRoles(Clickthrough, ["terms"]);

        session.RemoveProviderRoles([Clickthrough]);

        session.Roles.Should().BeEmpty();
        session.ProviderRoles.Should().BeEmpty();
    }
}
