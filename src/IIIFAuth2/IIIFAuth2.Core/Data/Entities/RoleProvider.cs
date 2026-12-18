using IIIFAuth2.Core.Models.Domain;

namespace IIIFAuth2.Core.Data.Entities;

/// <summary>
/// A RoleProvider contains configuration of how to get obtain roles from external provider.
/// </summary>
public class RoleProvider : IHaveCustomer
{
    public Guid Id { get; set; }
    public int Customer { get; set; }

    /// <summary>
    /// Name of provider, unique per customer. Used in access service URLs to choose this provider, e.g.
    /// /access/{customer}/{accessService}/{name}, so can't be "logout" or "oauth2"
    /// </summary>
    public string Name { get; set; } = null!;
    public RoleProviderConfiguration Configuration { get; set; } = null!;

    // ReSharper disable once CollectionNeverUpdated.Global
    public List<AccessService> AccessServices = new();
}