using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;
using MediatR;

namespace IIIFAuth2.API.Features.Access.Requests;

/// <summary>
/// Initiate a role-provision request, this can either initiate calls to determine roles, create user session and issue
/// a cookie or request a significant gesture be complete prior to issuing token
/// </summary>
public class InitiateRoleProvisionRequest : IRequest<HandleRoleProvisionResponse?>
{
    public int CustomerId { get; }
    public string AccessServiceName { get; }
    public Uri Origin { get; }

    /// <summary>
    /// Optional role-provider to use, if the access service offers several
    /// </summary>
    public Guid? RoleProviderId { get; }

    public InitiateRoleProvisionRequest(int customerId, string accessServiceName, Uri origin,
        Guid? roleProviderId = null)
    {
        CustomerId = customerId;
        AccessServiceName = accessServiceName;
        Origin = origin;
        RoleProviderId = roleProviderId;
    }
}

public class InitiateRoleProvisionRequestHandler : IRequestHandler<InitiateRoleProvisionRequest, HandleRoleProvisionResponse?>
{
    private readonly RoleProviderService roleProviderService;

    public InitiateRoleProvisionRequestHandler(RoleProviderService roleProviderService)
    {
        this.roleProviderService = roleProviderService;
    }
    
    public async Task<HandleRoleProvisionResponse?> Handle(InitiateRoleProvisionRequest request, CancellationToken cancellationToken)
    {
        var handled = await roleProviderService.HandleInitialRequest(request.CustomerId, request.AccessServiceName,
            request.Origin, request.RoleProviderId, cancellationToken);
        return handled;
    }
}