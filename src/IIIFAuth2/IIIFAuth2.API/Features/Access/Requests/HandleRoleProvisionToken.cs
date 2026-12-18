using IIIFAuth2.API.Infrastructure.Auth;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;
using MediatR;

namespace IIIFAuth2.API.Features.Access.Requests;

/// <summary>
/// Handle posted back token from significant gesture - this will initialise a user-session if token valid
/// or return an error message if invalid
/// </summary>
public class HandleRoleProvisionToken : IRequest<SignificantGestureResult>
{
    public string SingleUseToken { get; }

    public HandleRoleProvisionToken(string singleUseToken)
    {
        SingleUseToken = singleUseToken;
    }
}

/// <param name="ErrorMessage">Set if the token was invalid or expired</param>
/// <param name="StepsUri">Set if the gesture completed a step of a service, return to its steps page</param>
public record SignificantGestureResult(string? ErrorMessage, Uri? StepsUri = null);

public class HandleSignificantGestureHandler : IRequestHandler<HandleRoleProvisionToken, SignificantGestureResult>
{
    private readonly SessionManagementService sessionManagementService;
    private readonly RoleProviderService roleProviderService;
    private readonly ILogger<HandleSignificantGestureHandler> logger;
    private const string InvalidTokenError = "Token invalid or expired";

    public HandleSignificantGestureHandler(SessionManagementService sessionManagementService,
        RoleProviderService roleProviderService, ILogger<HandleSignificantGestureHandler> logger)
    {
        this.logger = logger;
        this.sessionManagementService = sessionManagementService;
        this.roleProviderService = roleProviderService;
    }
    
    public async Task<SignificantGestureResult> Handle(HandleRoleProvisionToken request,
        CancellationToken cancellationToken)
    {
        var result =
            await sessionManagementService.TryCreateSessionFromToken(request.SingleUseToken, cancellationToken);
        if (!result.Success) return new SignificantGestureResult(InvalidTokenError);

        try
        {
            return new SignificantGestureResult(null, await roleProviderService.GetStepsUri(result.Value!));
        }
        catch (Exception ex)
        {
            // the cookie is issued, closing the window lets the viewer carry on rather than showing an error
            logger.LogError(ex, "Error finding steps page for token {Token}", request.SingleUseToken);
            return new SignificantGestureResult(null);
        }
    }
}