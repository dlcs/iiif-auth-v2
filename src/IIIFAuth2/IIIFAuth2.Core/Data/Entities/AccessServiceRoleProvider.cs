namespace IIIFAuth2.Core.Data.Entities;

/// <summary>
/// Links an <see cref="AccessService"/> to one of the <see cref="RoleProvider"/>s it offers
/// </summary>
public class AccessServiceRoleProvider
{
    public Guid AccessServiceId { get; set; }
    public Guid RoleProviderId { get; set; }
}
