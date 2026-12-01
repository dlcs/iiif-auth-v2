using IIIFAuth2.API.Infrastructure.Auth.Models;

namespace IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;

public class HandleRoleProvisionResponse
{
    /// <summary>
    /// If true the user needs to carry out a gesture on dlcs domain prior to issuing cookie
    /// </summary>
    public bool SignificantGestureRequired { get; private init; }

    /// <summary>
    /// If true the RoleProvider has finished an no further action is required
    /// </summary>
    public bool RoleProvisionHandled { get; private init; }
    
    /// <summary>
    /// If true the RoleProvider request needs to be redirected to continue processing (e.g. for login to oidc provider)
    /// </summary>
    public bool RequiresRedirect { get; private init; }
    
    /// <summary>
    /// If true the RoleProvider request failed
    /// </summary>
    public bool IsError { get; private init; }
    
    public Uri? RedirectUri { get; private init; }

    public int? ErrorStatus { get; private init; }
    public string? ErrorMessage { get; private init; }

    public SignificantGestureModel? SignificantGestureModel { get; private init; }

    /// <summary>
    /// If set the user needs to enter an appointment key
    /// </summary>
    public AppointmentKeyModel? AppointmentKeyModel { get; private init; }

    /// <summary>
    /// If set the user needs to choose a role provider
    /// </summary>
    public ProviderChoiceModel? ProviderChoiceModel { get; private init; }

    public static HandleRoleProvisionResponse Handled() => new() { RoleProvisionHandled = true };

    public static HandleRoleProvisionResponse SignificantGesture(SignificantGestureModel model) => new()
        { SignificantGestureRequired = true, SignificantGestureModel = model };

    public static HandleRoleProvisionResponse AppointmentKey(AppointmentKeyModel model) => new()
        { AppointmentKeyModel = model };

    public static HandleRoleProvisionResponse ProviderChoice(ProviderChoiceModel model) => new()
        { ProviderChoiceModel = model };

    public static HandleRoleProvisionResponse Redirect(Uri redirectUri) =>
        new() { RedirectUri = redirectUri, RequiresRedirect = true };

    public static HandleRoleProvisionResponse Error(string message, int statusCode = 500) =>
        new() { IsError = true, ErrorMessage = message, ErrorStatus = statusCode };

    public static readonly HandleRoleProvisionResponse Empty = new();
}