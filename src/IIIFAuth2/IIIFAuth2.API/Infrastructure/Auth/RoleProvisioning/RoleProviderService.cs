using IIIFAuth2.API.Infrastructure.Auth.Models;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Appointments;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Oidc;
using IIIFAuth2.API.Infrastructure.Web;
using IIIFAuth2.API.Utils;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using Microsoft.EntityFrameworkCore;

namespace IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;

/// <summary>
/// Service for managing requests to provision roles and create user sessions
/// </summary>
public class RoleProviderService
{
    public const string DefaultSignInLabel = "Sign in";
    public const string DefaultAppointmentLabel = "Enter an appointment key";
    public const string DefaultChoiceTitle = "Choose how to continue";

    private readonly AuthServicesContext dbContext;
    private readonly ClickThroughProviderHandler clickthroughRoleHandler;
    private readonly OidcRoleProviderHandler oidcRoleProviderHandler;
    private readonly AppointmentProviderHandler appointmentProviderHandler;
    private readonly IHttpContextAccessor httpContextAccessor;
    private readonly IUrlPathProvider urlPathProvider;
    private readonly ILogger<RoleProviderService> logger;

    public RoleProviderService(
        AuthServicesContext dbContext,
        ClickThroughProviderHandler clickthroughRoleHandler,
        OidcRoleProviderHandler oidcRoleProviderHandler,
        AppointmentProviderHandler appointmentProviderHandler,
        IHttpContextAccessor httpContextAccessor,
        IUrlPathProvider urlPathProvider,
        ILogger<RoleProviderService> logger)
    {
        this.dbContext = dbContext;
        this.clickthroughRoleHandler = clickthroughRoleHandler;
        this.oidcRoleProviderHandler = oidcRoleProviderHandler;
        this.appointmentProviderHandler = appointmentProviderHandler;
        this.httpContextAccessor = httpContextAccessor;
        this.urlPathProvider = urlPathProvider;
        this.logger = logger;
    }

    /// <summary>
    /// Handle 'initial' role-provision request, which is when a user requests the access-service for the first time.
    /// If the access service offers several providers, and <paramref name="roleProviderName"/> isn't specified, the
    /// user is offered a choice of providers. Returns null if access service, or specified provider, not found.
    /// </summary>
    public async Task<HandleRoleProvisionResponse?> HandleInitialRequest(int customerId, string accessServiceName,
        Uri requestOrigin, string? roleProviderName = null, CancellationToken cancellationToken = default)
    {
        var accessService = await GetAccessServices(customerId, accessServiceName);
        if (accessService == null) return null;

        var providers = GetProviderConfigurationsForHost(accessService)
            .Where(p => roleProviderName == null ||
                        p.RoleProvider.Name.Equals(roleProviderName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        switch (providers.Count)
        {
            case 0:
                logger.LogDebug("AccessService '{AccessServiceId}' has no RoleProvider {RoleProviderName}",
                    accessService.Id, roleProviderName);
                return null;
            case > 1:
                return GetProviderChoice(accessService, providers, requestOrigin);
        }

        var (roleProvider, providerConfiguration) = providers[0];
        var providerId = roleProvider.Id;
        switch (providerConfiguration.Config)
        {
            case RoleProviderType.Clickthrough:
            {
                // By the time access-service is accessed the user has agreed to terms so we can complete request
                var clickthroughResult = await clickthroughRoleHandler.CompleteRequest(customerId, requestOrigin,
                    accessService, providerId, providerConfiguration, cancellationToken);
                return clickthroughResult;
            }
            case RoleProviderType.Oidc:
            {
                // For OIDC the initial request needs to head off to identity provider first
                var oidcResult = await oidcRoleProviderHandler.InitiateLoginRequest(customerId, requestOrigin,
                    accessService, providerId, providerConfiguration, cancellationToken);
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

        // Use the provider login was started with. Tokens issued before this was recorded have none, the service's
        // only OIDC provider is used for those
        var tokenProviderId = await dbContext.RoleProvisionTokens.AsNoTracking()
            .Where(t => t.Id == roleProvisionToken && t.Customer == customerId)
            .Select(t => t.RoleProviderId)
            .SingleOrDefaultAsync(cancellationToken);
        var oidcProviders = GetProviderConfigurationsForHost(accessService)
            .Where(p => p.Configuration is OidcConfiguration)
            .Where(p => tokenProviderId == null || p.RoleProvider.Id == tokenProviderId)
            .ToList();
        if (oidcProviders is not [var (roleProvider, providerConfiguration)])
        {
            logger.LogWarning(
                "AccessService '{AccessServiceId}' has {Count} OIDC RoleProviders matching token provider {RoleProviderId}, expected 1",
                accessService.Id, oidcProviders.Count, tokenProviderId);
            return HandleRoleProvisionResponse.Error("Auth code invalid");
        }

        var result = await oidcRoleProviderHandler.HandleLoginCallback(customerId, roleProvider.Id, roleProvisionToken, authCode,
            accessService, providerConfiguration, cancellationToken);
        return result;
    }

    /// <summary>
    /// Handle appointment key posted from appointment key form. Returns null if access service not found or does not
    /// offer an Appointment provider
    /// </summary>
    public async Task<HandleRoleProvisionResponse?> HandleAppointmentKey(int customerId, string accessServiceName,
        string? appointmentKey, Uri requestOrigin, CancellationToken cancellationToken = default)
    {
        var accessService = await GetAccessServices(customerId, accessServiceName);
        if (accessService == null) return null;

        var providerConfiguration = GetProviderConfigurationsForHost(accessService)
            .Select(p => p.Configuration)
            .FirstOrDefault(c => c is AppointmentConfiguration);
        if (providerConfiguration == null)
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

    /// <summary>
    /// Offer a link per interactive provider, labelled and ordered by the access service's link to the provider. Only
    /// Oidc and Appointment providers are combined in one service, others are logged and skipped
    /// </summary>
    private HandleRoleProvisionResponse GetProviderChoice(AccessService accessService,
        List<(RoleProvider RoleProvider, IProviderConfiguration Configuration)> providers, Uri requestOrigin)
    {
        var servicePath = urlPathProvider.GetAccessServicePath(accessService).ToString();
        var links = accessService.RoleProviderLinks.ToDictionary(l => l.RoleProviderId);
        var options = new List<ProviderChoiceOption>();
        foreach (var (roleProvider, configuration) in providers
                     .OrderBy(p => links.GetValueOrDefault(p.RoleProvider.Id)?.Ordinal ?? int.MaxValue)
                     .ThenBy(p => p.RoleProvider.Name, StringComparer.OrdinalIgnoreCase))
        {
            var defaultLabel = configuration switch
            {
                OidcConfiguration oidc => oidc.GestureTitle ?? DefaultSignInLabel,
                AppointmentConfiguration appointment => appointment.GestureTitle ?? DefaultAppointmentLabel,
                _ => null
            };
            var label = defaultLabel == null
                ? null
                : links.GetValueOrDefault(roleProvider.Id)?.Label?.Values.FirstOrDefault()?.FirstOrDefault() ??
                  defaultLabel;
            if (label == null)
            {
                logger.LogWarning("AccessService '{AccessServiceId}' offers non-interactive {ProviderType} provider {RoleProviderId} with others",
                    accessService.Id, configuration.Config, roleProvider.Id);
                continue;
            }

            var uri = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
                $"{servicePath}/{Uri.EscapeDataString(roleProvider.Name)}", "origin", requestOrigin.ToString());
            options.Add(new ProviderChoiceOption(label, new Uri(uri)));
        }

        var title = accessService.Label?.Values.FirstOrDefault()?.FirstOrDefault() ?? DefaultChoiceTitle;
        return HandleRoleProvisionResponse.ProviderChoice(new ProviderChoiceModel(title, options));
    }

    private List<(RoleProvider RoleProvider, IProviderConfiguration Configuration)> GetProviderConfigurationsForHost(
        AccessService accessService)
    {
        var host = httpContextAccessor.SafeHttpContext().Request.Host.Value ?? string.Empty;
        logger.LogTrace("Getting provider configurations for host {Host}", host);

        var configurations = new List<(RoleProvider, IProviderConfiguration)>();
        foreach (var roleProvider in accessService.RoleProviders)
        {
            var configuration = roleProvider.Configuration.GetConfigurationOrDefault(host);
            if (configuration == null)
            {
                logger.LogWarning("RoleProvider '{RoleProviderId}' has no configuration for host {Host}",
                    roleProvider.Id, host);
                continue;
            }
            configurations.Add((roleProvider, configuration));
        }

        if (configurations.Count == 0)
        {
            logger.LogWarning(
                "AccessService '{AccessServiceId}' ({CustomerId}:{AccessServiceName}) has no RoleProvider",
                accessService.Id, accessService.Customer, accessService.Name);
        }
        return configurations;
    }
}