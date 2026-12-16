using IIIFAuth2.API.Infrastructure.Auth.Models;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Appointments;
using IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning.Oidc;
using IIIF.Presentation;
using IIIFAuth2.API.Infrastructure.Web;
using IIIFAuth2.API.Utils;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using Microsoft.EntityFrameworkCore;
using Z.EntityFramework.Plus;

namespace IIIFAuth2.API.Infrastructure.Auth.RoleProvisioning;

/// <summary>
/// Service for managing requests to provision roles and create user sessions
/// </summary>
public class RoleProviderService
{
    public const string DefaultSignInLabel = "Sign in";
    public const string DefaultAppointmentLabel = "Enter an appointment key";
    public const string DefaultClickthroughLabel = "Accept the terms";
    public const string DefaultStepsTitle = "Complete these steps to continue";

    private readonly AuthServicesContext dbContext;
    private readonly ClickThroughProviderHandler clickthroughRoleHandler;
    private readonly OidcRoleProviderHandler oidcRoleProviderHandler;
    private readonly AppointmentProviderHandler appointmentProviderHandler;
    private readonly IHttpContextAccessor httpContextAccessor;
    private readonly IUrlPathProvider urlPathProvider;
    private readonly SessionManagementService sessionManagementService;
    private readonly ILogger<RoleProviderService> logger;

    public RoleProviderService(
        AuthServicesContext dbContext,
        ClickThroughProviderHandler clickthroughRoleHandler,
        OidcRoleProviderHandler oidcRoleProviderHandler,
        AppointmentProviderHandler appointmentProviderHandler,
        IHttpContextAccessor httpContextAccessor,
        IUrlPathProvider urlPathProvider,
        SessionManagementService sessionManagementService,
        ILogger<RoleProviderService> logger)
    {
        this.dbContext = dbContext;
        this.clickthroughRoleHandler = clickthroughRoleHandler;
        this.oidcRoleProviderHandler = oidcRoleProviderHandler;
        this.appointmentProviderHandler = appointmentProviderHandler;
        this.httpContextAccessor = httpContextAccessor;
        this.urlPathProvider = urlPathProvider;
        this.sessionManagementService = sessionManagementService;
        this.logger = logger;
    }

    /// <summary>
    /// Handle 'initial' role-provision request, which is when a user requests the access-service for the first time.
    /// If the access service offers several providers, and <paramref name="roleProviderName"/> isn't specified, the
    /// user is offered the steps to complete, one per provider. Returns null if access service, or specified
    /// provider, not found.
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

        if (ShouldRenderSteps(accessService, roleProviderName, providers))
            return await GetSteps(accessService, providers, requestOrigin, cancellationToken);

        // names are unique per customer, so a named step matches at most one provider
        if (providers.Count == 0)
        {
            logger.LogDebug("AccessService '{AccessServiceId}' has no RoleProvider {RoleProviderName}",
                accessService.Id, roleProviderName);
            return null;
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
                return RedirectToStepsIfCombined(accessService, clickthroughResult, requestOrigin);
            }
            case RoleProviderType.Oidc:
            {
                // For OIDC the initial request needs to head off to identity provider first
                var oidcResult = await oidcRoleProviderHandler.InitiateLoginRequest(customerId, requestOrigin,
                    accessService, providerId, urlPathProvider.GetOAuthCallbackPath(customerId, roleProvider.Name),
                    providerConfiguration, cancellationToken);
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

    /// <summary>
    /// Handle the callback from an identity provider. <paramref name="callbackName"/> is the role-provider's name, or
    /// for callbacks registered before they were per role-provider, the name of an access service offering it.
    /// Returns null if the access service of a known token isn't found
    /// </summary>
    public async Task<HandleRoleProvisionResponse?> HandleOidcCallback(int customerId, string callbackName,
        string roleProvisionToken, string authCode, CancellationToken cancellationToken = default)
    {
        // The token records the provider and service sign-in started with. Tokens issued before they were recorded
        // came to a per-service callback, so the service is named and its only OIDC provider is used
        var token = await dbContext.RoleProvisionTokens.AsNoTracking()
            .Where(t => t.Id == roleProvisionToken && t.Customer == customerId)
            .Select(t => new { t.RoleProviderId, t.AccessServiceId, t.Origin })
            .SingleOrDefaultAsync(cancellationToken);
        if (token == null)
        {
            // e.g. expired and cleaned up. The callback name may be a provider's, so it can't identify a service
            logger.LogInformation("Received unknown state token {Token} in OIDC callback {CallbackName}",
                roleProvisionToken, callbackName);
            return HandleRoleProvisionResponse.Error("Auth code invalid");
        }

        var accessService = token.AccessServiceId == null
            ? await GetAccessServices(customerId, callbackName)
            : await AccessServiceLookup.GetById(dbContext, customerId, token.AccessServiceId.Value);
        if (accessService == null) return null;

        var tokenProviderId = token.RoleProviderId;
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

        // The IdP calls back to the URL sign-in started with: the provider's, or a legacy one of a service offering it
        if (!callbackName.Equals(roleProvider.Name, StringComparison.OrdinalIgnoreCase) &&
            !callbackName.Equals(accessService.Name, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("OIDC callback '{CallbackName}' doesn't match RoleProvider {RoleProviderId} or AccessService {AccessServiceId}",
                callbackName, roleProvider.Id, accessService.Id);
            return HandleRoleProvisionResponse.Error("Auth code invalid");
        }

        // The token exchange must send the redirect_uri the login used, which is the URL called back
        var result = await oidcRoleProviderHandler.HandleLoginCallback(customerId, roleProvider.Id, roleProvisionToken,
            authCode, urlPathProvider.GetOAuthCallbackPath(customerId, callbackName), providerConfiguration,
            cancellationToken);
        return RedirectToStepsIfCombined(accessService, result, new Uri(token.Origin));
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

        var result = await appointmentProviderHandler.CompleteRequest(customerId, appointmentKey, requestOrigin,
            accessService, providerConfiguration, cancellationToken);
        return RedirectToStepsIfCombined(accessService, result, requestOrigin);
    }

    private Task<AccessService?> GetAccessServices(int customerId, string accessServiceName)
        => AccessServiceLookup.GetByName(dbContext, customerId, accessServiceName);

    /// <summary>
    /// A step of a service requiring all its providers is done, return to the service's steps page (which closes the
    /// window once every step is done) rather than closing the window
    /// </summary>
    /// <remarks>A step needing a significant gesture returns via <see cref="GetStepsUri"/> after the gesture</remarks>
    private HandleRoleProvisionResponse RedirectToStepsIfCombined(AccessService accessService,
        HandleRoleProvisionResponse result, Uri requestOrigin)
        => accessService.RoleProviders.Count > 1 && result.RoleProvisionHandled
            ? HandleRoleProvisionResponse.Redirect(StepsUri(accessService, requestOrigin.ToString()))
            : result;

    /// <summary>
    /// Get the steps page to return to after a significant gesture, if the gesture's token was for a step of a service
    /// requiring all of its providers. The token is server-side so nothing here comes from the posted form
    /// </summary>
    public async Task<Uri?> GetStepsUri(RoleProvisionToken token)
    {
        if (token.AccessServiceId is not { } accessServiceId) return null;
        var accessService = await AccessServiceLookup.GetById(dbContext, token.Customer, accessServiceId);
        return accessService?.RoleProviders.Count > 1 ? StepsUri(accessService, token.Origin) : null;
    }

    private Uri StepsUri(AccessService accessService, string origin)
        => new(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
            urlPathProvider.GetAccessServicePath(accessService).ToString(), "origin", origin));

    /// <summary>
    /// Offer a step per Oidc, Appointment or Clickthrough provider, labelled and ordered by the access service's link to
    /// the provider. Others are logged and skipped. A clickthrough step shows the terms accepted by completing it. A
    /// step is marked done if the current session has its roles or appointments, and once every step is done the
    /// request is handled
    /// </summary>
    private async Task<HandleRoleProvisionResponse> GetSteps(AccessService accessService,
        List<(RoleProvider RoleProvider, IProviderConfiguration Configuration)> providers, Uri requestOrigin,
        CancellationToken cancellationToken)
    {
        var doneProviders = await sessionManagementService.GetCurrentSessionRoleProviderIds(accessService.Customer,
            requestOrigin.ToString(), cancellationToken);
        var servicePath = urlPathProvider.GetAccessServicePath(accessService).ToString();
        var links = accessService.RoleProviderLinks.ToDictionary(l => l.RoleProviderId);
        var customerServices =
            (await dbContext.AccessServices.GetCachedCustomerRecords(accessService.Customer, CacheKeys.AccessService))
            .ToList();
        var steps = new List<StepModel>();
        foreach (var (roleProvider, configuration) in providers
                     .OrderBy(p => links.GetValueOrDefault(p.RoleProvider.Id)?.Ordinal ?? int.MaxValue)
                     .ThenBy(p => p.RoleProvider.Name, StringComparer.OrdinalIgnoreCase))
        {
            // a clickthrough's terms are the wording of its own service, as a client shows them before opening it
            var ownService = configuration is ClickthroughConfiguration
                ? customerServices.FirstOrDefault(s => s.RoleProviders is [var only] && only.Id == roleProvider.Id)
                : null;
            var defaultLabel = configuration switch
            {
                OidcConfiguration oidc => oidc.GestureTitle ?? DefaultSignInLabel,
                AppointmentConfiguration appointment => appointment.GestureTitle ?? DefaultAppointmentLabel,
                ClickthroughConfiguration clickthrough => FirstValue(ownService?.ConfirmLabel) ??
                                                          clickthrough.GestureTitle ?? DefaultClickthroughLabel,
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
            var terms = configuration is ClickthroughConfiguration clickthroughConfiguration
                ? GetTerms(ownService, clickthroughConfiguration)
                : [];
            steps.Add(new StepModel(label, new Uri(uri), doneProviders.Contains(roleProvider.Id), terms));
        }

        if (steps.Count > 0 && steps.All(s => s.Done))
            return HandleRoleProvisionResponse.Handled();

        var title = accessService.Label?.Values.FirstOrDefault()?.FirstOrDefault() ?? DefaultStepsTitle;
        return HandleRoleProvisionResponse.Steps(new StepsModel(title, steps));
    }

    private static string? FirstValue(IIIF.Presentation.V3.Strings.LanguageMap? map)
        => map?.Values.FirstOrDefault()?.FirstOrDefault();

    /// <summary>
    /// The terms the user accepts by completing a clickthrough step: its own service's heading and note, else the
    /// provider's gesture message. Returned as HTML safe to render: the heading and note can contain customer-set
    /// HTML (e.g. a link to the full terms), sanitised to the IIIF subset, and the gesture message is plain text
    /// </summary>
    /// <remarks>
    /// The page is on the domain issuing the auth cookie, so the sanitiser runs on every value. ignoreNonHtml: false,
    /// as the default returns values not wrapped in a tag unsanitised
    /// </remarks>
    private static List<string> GetTerms(AccessService? ownService, ClickthroughConfiguration configuration)
    {
        var terms = new[] { FirstValue(ownService?.Heading), FirstValue(ownService?.Note) }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!.SanitiseHtml(ignoreNonHtml: false))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        if (terms.Count == 0 && !string.IsNullOrWhiteSpace(configuration.GestureMessage))
            terms.Add(System.Net.WebUtility.HtmlEncode(configuration.GestureMessage));
        return terms;
    }

    /// <summary>
    /// Render the steps page if the service itself (not one of its steps) was opened, it offers several providers and
    /// at least one is configured for this host. Counts the service's providers rather than those configured for the
    /// host: opening the only configured one directly would return to the service, and so to itself, when completed
    /// </summary>
    private static bool ShouldRenderSteps(AccessService accessService, string? roleProviderName,
        List<(RoleProvider RoleProvider, IProviderConfiguration Configuration)> providers)
        => roleProviderName == null && accessService.RoleProviders.Count > 1 && providers.Count > 0;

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