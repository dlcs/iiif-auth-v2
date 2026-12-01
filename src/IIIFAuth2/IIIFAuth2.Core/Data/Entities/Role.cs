namespace IIIFAuth2.Core.Data.Entities;

/// <summary>
/// Maps a DLCS Role to AccessService
/// </summary>
public class Role : IHaveCustomer
{
    /// <summary>
    /// The URI of the role, e.g. https://api.dlcs.io/customers/99/roles/secret
    /// </summary>
    public string Id { get; set; } = null!;
    public int Customer { get; set; }

    /// <summary>
    /// The RoleProvider offered for this role - its access service is rendered on IIIF manifests
    /// </summary>
    /// <remarks>
    /// Other providers may also be able to grant this role (e.g. via OIDC claim mapping), this is the one offered
    /// </remarks>
    public Guid RoleProviderId { get; set; }
    
    public string Name { get; set; } = null!;
}