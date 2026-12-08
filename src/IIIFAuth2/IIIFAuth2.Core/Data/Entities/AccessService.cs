using IIIF.Presentation.V3.Strings;

namespace IIIFAuth2.Core.Data.Entities;

/// <summary>
/// Contains relevant details to render IIIF AccessService
/// </summary>
public class AccessService : IHaveCustomer
{
    public Guid Id { get; set; }
    public int Customer { get; set; } 

    public string Name { get; set; } = null!;
    
    /// <summary>
    /// The profile of the service - active/kiosk/external
    /// </summary>
    public string Profile { get; set; } = null!;
    
    /// <summary>
    /// The name of the access service.
    /// </summary>
    public LanguageMap? Label { get; set; }
    
    /// <summary>
    /// Heading text to be shown with the user interface element that opens the access service.
    /// </summary>
    public LanguageMap? Heading { get; set; }
    
    /// <summary>
    /// Additional text to be shown with the user interface element that opens the access service. 
    /// </summary>
    public LanguageMap? Note { get; set; }
    
    /// <summary>
    /// The label for the user interface element that opens the access service.
    /// </summary>
    public LanguageMap? ConfirmLabel { get; set; }
    
    /// <summary>
    /// The name of the logout service. Optional, default used if not present.
    /// </summary>
    public LanguageMap? LogoutLabel { get; set; }
    
    /// <summary>
    /// Default heading text to render if an error occurs on AccessToken service
    /// </summary>
    public LanguageMap? AccessTokenErrorHeading { get; set; }
    
    /// <summary>
    /// Default heading text to render if an error occurs on AccessToken service
    /// </summary>
    public LanguageMap? AccessTokenErrorNote { get; set; }
    
    /// <summary>
    /// The role-providers offered by this access service. More than 1 interactive provider renders a choice page
    /// </summary>
    public List<RoleProvider> RoleProviders { get; set; } = new();

    /// <summary>
    /// If true the user must complete every one of <see cref="RoleProviders"/> (e.g. sign in AND enter an appointment
    /// key), rendered as steps. Otherwise the user picks one of them. Used for AND role entries
    /// </summary>
    public bool RequireAll { get; set; }

    /// <summary>
    /// How each of <see cref="RoleProviders"/> is presented by this access service
    /// </summary>
    public List<AccessServiceRoleProvider> RoleProviderLinks { get; set; } = new();
}