using IIIFAuth2.API.Features.Access.Requests;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;
using IIIFAuth2.API.Infrastructure.Web;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IIIFAuth2.API.Features.Access;

/// <summary>
/// Controller for IIIF Authorization Flow 2.0 endpoints
/// </summary>
[ApiController]
[Route("[controller]")]
public class AccessController : AuthBaseController
{
    public AccessController(IMediator mediator, ILogger<AccessController> logger) : base(mediator, logger)
    {
    }

    /// <summary>
    /// Handle Client interaction with Access Service as detailed in
    /// https://iiif.io/api/auth/2.0/#interaction-with-access-services
    /// </summary>
    [HttpGet]
    [Route("{customerId}/{accessServiceName}")]
    public Task<IActionResult> AccessService(
        [FromRoute] int customerId,
        [FromRoute] string accessServiceName,
        [FromQuery] Uri origin,
        CancellationToken cancellationToken)
    {
        var initiate = new InitiateRoleProvisionRequest(customerId, accessServiceName, origin);
        return RoleProvisionResponseConverter(initiate, accessServiceName, cancellationToken);
    }

    /// <summary>
    /// Handle Client interaction with a specific role-provider of an Access Service that offers several, e.g. from
    /// the steps page
    /// </summary>
    [HttpGet]
    [Route("{customerId}/{accessServiceName}/{roleProviderName}")]
    public Task<IActionResult> AccessServiceProvider(
        [FromRoute] int customerId,
        [FromRoute] string accessServiceName,
        [FromRoute] string roleProviderName,
        [FromQuery] Uri origin,
        CancellationToken cancellationToken)
    {
        var initiate = new InitiateRoleProvisionRequest(customerId, accessServiceName, origin, roleProviderName);
        return RoleProvisionResponseConverter(initiate, accessServiceName, cancellationToken);
    }

    /// <summary>
    /// Handle appointment key posted from appointment key form, rendered by Appointment access services
    /// </summary>
    [HttpPost]
    [Route("{customerId}/{accessServiceName}")]
    public Task<IActionResult> AppointmentKey(
        [FromRoute] int customerId,
        [FromRoute] string accessServiceName,
        [FromForm] string? appointmentKey,
        [FromForm] Uri origin,
        CancellationToken cancellationToken)
    {
        var request = new HandleAppointmentKeyRequest(customerId, accessServiceName, appointmentKey, origin);
        return RoleProvisionResponseConverter(request, accessServiceName, cancellationToken);
    }

    /// <summary>
    /// Handle post back for page that is required to users to perform a 'significant gesture' on DLCS domain.
    /// This is required for us to issue a cookie to user. 
    /// </summary>
    [HttpPost]
    [Route("{customerId}/gesture")]
    public async Task<IActionResult> SignificantGesture(
        [FromForm] string singleUseToken,
        CancellationToken cancellationToken)
    {
        return await HandleRequest(async () =>
        {
            var initiate = new HandleRoleProvisionToken(singleUseToken);
            var result = await Mediator.Send(initiate, cancellationToken);

            return result.StepsUri != null
                ? Redirect(result.StepsUri.ToString())
                : View("CloseWindow", result.ErrorMessage);
        });
    }

    /// <summary>
    /// Callback handler after user has authenticated with 3rd party oauth provider. <paramref name="callbackName"/> is
    /// the role-provider name, or an access service name for callbacks registered before they were per role-provider
    /// </summary>
    [HttpGet]
    [Route("{customerId}/{callbackName}/oauth2/callback")]
    public Task<IActionResult> Oauth2Callback(
            [FromRoute] int customerId,
            [FromRoute] string callbackName,
            [FromQuery] string code,
            [FromQuery(Name = "state")] string roleProvisionToken,
            CancellationToken cancellationToken)
    {
        var oauth2Callback = new HandleOAuth2Callback(customerId, callbackName, code, roleProvisionToken);
        return RoleProvisionResponseConverter(oauth2Callback, callbackName, cancellationToken);
    }

    /// <summary>
    /// IIIF Authorization logout service 
    /// https://iiif.io/api/auth/2.0/#logout-service
    /// </summary>
    /// <remarks>Client opens this in a separate tab or window, so render a page that closes it</remarks>
    [HttpGet]
    [Route("{customerId}/{accessServiceName}/logout")]
    public async Task<IActionResult> AccessService(
        [FromRoute] int customerId,
        [FromRoute] string accessServiceName,
        CancellationToken cancellationToken)
    {
        return await HandleRequest(async () =>
        {
            var logout = new HandleLogoutRequest(customerId, accessServiceName);
            await Mediator.Send(logout, cancellationToken);

            return View("CloseWindow", "You have been logged out");
        });
    }

    private async Task<IActionResult> RoleProvisionResponseConverter(IRequest<HandleRoleProvisionResponse?> request,
        string accessServiceName, CancellationToken cancellationToken)
    {
        return await HandleRequest(async () =>
        {
            var provisionRoleResponse = await Mediator.Send(request, cancellationToken);

            if (provisionRoleResponse == null)
            {
                return NotFound($"AccessService {accessServiceName} not found");
            }

            if (provisionRoleResponse.RequiresRedirect)
            {
                return Redirect(provisionRoleResponse.RedirectUri!.ToString());
            }

            if (provisionRoleResponse.SignificantGestureRequired)
            {
                return View("SignificantGesture", provisionRoleResponse.SignificantGestureModel);
            }

            if (provisionRoleResponse.StepsModel != null)
            {
                return View("Steps", provisionRoleResponse.StepsModel);
            }

            if (provisionRoleResponse.AppointmentKeyModel != null)
            {
                return View("AppointmentKey", provisionRoleResponse.AppointmentKeyModel);
            }

            if (provisionRoleResponse.RoleProvisionHandled)
            {
                return View("CloseWindow");
            }
            
            // Below here are errors but rather than return a 500, return the closeWindow view. This will allow the
            // viewer to continue (and fail) the auth flow.
            if (provisionRoleResponse.IsError)
            {
                return View("CloseWindow");
            }

            Logger.LogWarning("RoleProvisionResponseConverter could not determine appropriate response");
            return View("CloseWindow");
        });
    }
}