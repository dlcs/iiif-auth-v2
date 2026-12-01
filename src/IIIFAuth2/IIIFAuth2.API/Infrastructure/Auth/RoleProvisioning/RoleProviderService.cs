using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Appointments;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Oidc;
using IIIFAuth2.API.Utils;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;

namespace IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;

/// <summary>
/// Service for managing requests to provision roles and create user sessions
/// </summary>
public class RoleProviderService
{
    private readonly AuthServicesContext dbContext;
    private readonly ClickThroughProviderHandler clickthroughRoleHandler;
    private readonly OidcRoleProviderHandler oidcRoleProviderHandler;
    private readonly AppointmentProviderHandler appointmentProviderHandler;
    private readonly IHttpContextAccessor httpContextAccessor;
    private readonly ILogger<RoleProviderService> logger;

    public RoleProviderService(
        AuthServicesContext dbContext,
        ClickThroughProviderHandler clickthroughRoleHandler,
        OidcRoleProviderHandler oidcRoleProviderHandler,
        AppointmentProviderHandler appointmentProviderHandler,
        IHttpContextAccessor httpContextAccessor,
        ILogger<RoleProviderService> logger)
    {
        this.dbContext = dbContext;
        this.clickthroughRoleHandler = clickthroughRoleHandler;
        this.oidcRoleProviderHandler = oidcRoleProviderHandler;
        this.appointmentProviderHandler = appointmentProviderHandler;
        this.httpContextAccessor = httpContextAccessor;
        this.logger = logger;
    }

    /// <summary>
    /// Handle 'initial' role-provision request, which is when a user requests the access-service for the first time.
    /// </summary>
    public async Task<HandleRoleProvisionResponse?> HandleInitialRequest(int customerId, string accessServiceName,
        Uri requestOrigin, CancellationToken cancellationToken = default)
    {
        var accessService = await GetAccessServices(customerId, accessServiceName);
        if (accessService == null) return null;
        
        var providerConfiguration = GetProviderConfigurationForHost(accessService);
        if (providerConfiguration == null) return null;
        
        switch (providerConfiguration.Config)
        {
            case RoleProviderType.Clickthrough:
            {
                // By the time access-service is accessed the user has agreed to terms so we can complete request
                var clickthroughResult = await clickthroughRoleHandler.CompleteRequest(customerId, requestOrigin,
                    accessService, providerConfiguration, cancellationToken);
                return clickthroughResult;
            }
            case RoleProviderType.Oidc:
            {
                // For OIDC the initial request needs to head off to identity provider first
                var oidcResult = await oidcRoleProviderHandler.InitiateLoginRequest(customerId, requestOrigin,
                    accessService, providerConfiguration, cancellationToken);
                return oidcResult;
            }
            case RoleProviderType.IpRestriction:
            {
                // IpRestriction roles are evaluated per-request from client IP, there is nothing to provision
                logger.LogWarning("AccessService '{AccessServiceId}' uses IpRestriction and is not interactive",
                    accessService.Id);
                return HandleRoleProvisionResponse.Error(
                    $"Access service '{accessService.Name}' is not interactive", 400);
            }
            case RoleProviderType.Appointment:
                // Render form for user to enter appointment key, the session is created when that is posted
                return appointmentProviderHandler.InitiateRequest(requestOrigin, accessService,
                    providerConfiguration);
            default:
                throw new ArgumentOutOfRangeException(nameof(providerConfiguration.Config),
                    $"Role provider configuration type {providerConfiguration.Config} unknown");
        }
    }

    public async Task<HandleRoleProvisionResponse?> HandleOidcCallback(int customerId, string accessServiceName,
        string roleProvisionToken, string authCode, CancellationToken cancellationToken = default)
    {
        var accessService = await GetAccessServices(customerId, accessServiceName);
        if (accessService == null) return null;

        var providerConfiguration = GetProviderConfigurationForHost(accessService);
        if (providerConfiguration == null) return null;
        
        var result = await oidcRoleProviderHandler.HandleLoginCallback(customerId, roleProvisionToken, authCode,
            accessService, providerConfiguration, cancellationToken);
        return result;
    }

    /// <summary>
    /// Handle appointment key posted from appointment key form. Returns null if access service not found or is not an
    /// Appointment access service
    /// </summary>
    public async Task<HandleRoleProvisionResponse?> HandleAppointmentKey(int customerId, string accessServiceName,
        string? appointmentKey, Uri requestOrigin, CancellationToken cancellationToken = default)
    {
        var accessService = await GetAccessServices(customerId, accessServiceName);
        if (accessService == null) return null;

        var providerConfiguration = GetProviderConfigurationForHost(accessService);
        if (providerConfiguration is not AppointmentConfiguration)
        {
            logger.LogDebug("Appointment key posted to non-appointment AccessService '{AccessServiceId}'",
                accessService.Id);
            return null;
        }

        return await appointmentProviderHandler.CompleteRequest(customerId, appointmentKey, requestOrigin,
            accessService, providerConfiguration, cancellationToken);
    }

    private async Task<AccessService?> GetAccessServices(int customerId, string accessServiceName)
    {
        var customerServices = await dbContext.AccessServices.GetCachedCustomerRecords(customerId, CacheKeys.AccessService);

        var accessService = customerServices
            .SingleOrDefault(s => s.Name.Equals(accessServiceName, StringComparison.OrdinalIgnoreCase));
        return accessService;
    }

    private IProviderConfiguration? GetProviderConfigurationForHost(AccessService accessService)
    {
        // shortcut: only single-provider services are supported, multi-provider choice page to follow
        if (accessService.RoleProviders is not [var roleProvider])
        {
            logger.LogWarning(
                "AccessService '{AccessServiceId}' ({CustomerId}:{AccessServiceName}) has {Count} RoleProviders, expected 1",
                accessService.Id, accessService.Customer, accessService.Name, accessService.RoleProviders.Count);
            return null;
        }
        
        var currentRequest = httpContextAccessor.SafeHttpContext().Request;
        var host = currentRequest.Host.Value ?? string.Empty;
        logger.LogTrace("Getting provider configuration for host {Host}", host);
        
        var providerConfiguration = roleProvider.Configuration.GetConfiguration(host);
        return providerConfiguration;
    }
}