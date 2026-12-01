using IIIF.Presentation.V3.Strings;

namespace IIIFAuth2.Core.Data.Entities;

/// <summary>
/// Links an <see cref="AccessService"/> to one of the <see cref="RoleProvider"/>s it offers
/// </summary>
public class AccessServiceRoleProvider
{
    public Guid AccessServiceId { get; set; }
    public Guid RoleProviderId { get; set; }

    /// <summary>
    /// Optional label for this provider on the access service's provider choice page, e.g. "Sign in with your
    /// University account". Defaults to the provider's gestureTitle
    /// </summary>
    public LanguageMap? Label { get; set; }

    /// <summary>
    /// Optional position of this provider on the provider choice page, lowest first. Unset are last, by name
    /// </summary>
    public int? Ordinal { get; set; }
}
