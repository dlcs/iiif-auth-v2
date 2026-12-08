using IIIFAuth2.API.Infrastructure.Web;
using IIIFAuth2.API.Models.Converters;
using IIIFAuth2.API.Models.Domain;
using IIIFAuth2.API.Models.Result;
using IIIFAuth2.API.Settings;
using IIIFAuth2.API.Utils;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using MediatR;
using Microsoft.Extensions.Options;

namespace IIIFAuth2.API.Features.Presentation.Requests;

/// <summary>
/// Request to generate IIIF Services definition for auth services for specified deliverable + roles
/// </summary>
public class GetServicesDescription : IRequest<IIIFResourceResponse>
{
    public DeliverableId DeliverableId { get; }

    public IReadOnlyList<RoleEntry> Roles { get; }

    public GetServicesDescription(string deliverableId, string roles)
    {
        DeliverableId = DeliverableId.FromString(deliverableId);
        Roles = RoleEntry.ParseList(roles);
    }
}

public class GetServicesDescriptionHandler : IRequestHandler<GetServicesDescription, IIIFResourceResponse>
{
    private readonly AuthServicesContext dbContext;
    private readonly ILogger<GetServicesDescriptionHandler> logger;
    private readonly IUrlPathProvider urlPathProvider;
    private readonly ApiSettings apiSettings;

    public GetServicesDescriptionHandler(
        AuthServicesContext dbContext,
        IUrlPathProvider urlPathProvider,
        IOptions<ApiSettings> apiOptions,
        ILogger<GetServicesDescriptionHandler> logger)
    {
        this.dbContext = dbContext;
        this.urlPathProvider = urlPathProvider;
        apiSettings = apiOptions.Value;
        this.logger = logger;
    }
    
    public async Task<IIIFResourceResponse> Handle(GetServicesDescription request, CancellationToken cancellationToken)
    {
        var customerId = request.DeliverableId.Customer;
        var customerServices =
            (await dbContext.AccessServices.GetCachedCustomerRecords(customerId, CacheKeys.AccessService)).ToList();
        var customerRoles = await dbContext.Roles.GetCachedCustomerRecords(customerId, CacheKeys.Roles);

        var providerNames = new Dictionary<Guid, string>();
        var accessServices = GetAccessServices(request.Roles, customerRoles, customerServices, providerNames);
        if (accessServices.Count == 0) return IIIFResourceResponse.NotFound("Requested roles not found");

        try
        {
            var probeService = accessServices.ToProbeService(urlPathProvider, request.DeliverableId,
                apiSettings.UseGenericLocationWording, providerNames);
            return IIIFResourceResponse.Success(probeService);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error building IIIF services description for {@Request}", request);
            return IIIFResourceResponse.Failure("Error building IIIF services description");
        }
    }

    /// <summary>
    /// Get access services for the requested role entries, ordered external, interactive then clickthrough (some
    /// clients only use the first 'active' service):
    ///  * external - one per IpRestriction provider, only for entries made entirely of IP roles. In a mixed entry
    ///    location alone doesn't grant access, so the probe explains location instead
    ///  * interactive (Oidc + Appointment) AND - per entry needing several, the service requiring all of exactly those
    ///    providers, as offering each provider doesn't say that all are needed
    ///  * interactive OR - one service for the rest, whose providers match exactly, else the smallest that contains
    ///    them all. If that offers more than the one provider needed, its id opens that provider directly (added to
    ///    <paramref name="providerNames"/>) so the user doesn't choose between providers that won't work
    ///  * clickthrough - one per provider, as each has its own terms
    /// </summary>
    private List<AccessService> GetAccessServices(IReadOnlyList<RoleEntry> entries, IEnumerable<Role> customerRoles,
        List<AccessService> customerServices, Dictionary<Guid, string> providerNames)
    {
        var roleProviderIds = customerRoles.ToDictionary(r => r.Id, r => r.RoleProviderId);
        // providers offered by no service are irrelevant here, so types come from the services' providers
        var providerTypes = customerServices
            .SelectMany(s => s.RoleProviders)
            .DistinctBy(p => p.Id)
            .ToDictionary(p => p.Id,
                p => p.Configuration.GetConfigurationOrDefault(RoleProviderConfiguration.DefaultKey)?.Config);

        var ipProviders = new List<Guid>();
        var allRequiredServices = new List<AccessService?>();
        var interactiveProviders = new List<Guid>();
        var clickthroughProviders = new List<Guid>();
        foreach (var entry in entries)
        {
            var providers = entry.Roles
                .Where(roleProviderIds.ContainsKey)
                .Select(r => roleProviderIds[r])
                .Where(providerTypes.ContainsKey)
                .ToList();
            var ipOnly = providers.Count == entry.Roles.Count &&
                         providers.All(p => providerTypes[p] == RoleProviderType.IpRestriction);
            var entryInteractive = providers
                .Where(p => providerTypes[p] is RoleProviderType.Oidc or RoleProviderType.Appointment)
                .Distinct()
                .ToList();
            if (entryInteractive.Count > 1)
                allRequiredServices.AddRange(FindAllRequiredServices(customerServices, entryInteractive));

            foreach (var provider in providers)
            {
                switch (providerTypes[provider])
                {
                    case RoleProviderType.IpRestriction when ipOnly:
                        ipProviders.Add(provider);
                        break;
                    case RoleProviderType.Oidc or RoleProviderType.Appointment when entryInteractive.Count == 1:
                        interactiveProviders.Add(provider);
                        break;
                    case RoleProviderType.Clickthrough:
                        clickthroughProviders.Add(provider);
                        break;
                }
            }
        }

        var services = ipProviders.Distinct().Select(p => FindService(customerServices, [p])).ToList();
        var interactive = interactiveProviders.Distinct().ToList();
        var interactiveServices = FindInteractiveServices(customerServices, interactive).ToList();
        if (interactive is [var single] && interactiveServices is [{ RoleProviders.Count: > 1 } superset])
            providerNames[superset.Id] = superset.RoleProviders.Single(p => p.Id == single).Name;
        services.AddRange(allRequiredServices);
        services.AddRange(interactiveServices);
        services.AddRange(clickthroughProviders.Distinct().Select(p => FindService(customerServices, [p])));

        return services.OfType<AccessService>().DistinctBy(s => s.Id).ToList();
    }

    private IEnumerable<AccessService?> FindInteractiveServices(List<AccessService> customerServices,
        List<Guid> providers)
    {
        if (providers.Count == 0) return [];

        var service = FindService(customerServices, providers);
        if (service != null) return [service];

        // misconfigured, the customer should have a service offering all interactive providers
        logger.LogError(
            "Customer {CustomerId} has no access service offering role providers {RoleProviderIds}, using individual services",
            customerServices.FirstOrDefault()?.Customer, providers);
        return providers.Select(p => FindService(customerServices, [p]));
    }

    /// <summary>
    /// Find the service requiring all of exactly <paramref name="providers"/>, for an AND entry
    /// </summary>
    private IEnumerable<AccessService?> FindAllRequiredServices(List<AccessService> customerServices,
        List<Guid> providers)
    {
        var service = customerServices.FirstOrDefault(s =>
            s.RequireAll && s.RoleProviders.Count == providers.Count &&
            providers.All(p => s.RoleProviders.Any(rp => rp.Id == p)));
        if (service != null) return [service];

        // misconfigured, the customer should have a service requiring all of them
        logger.LogError(
            "Customer {CustomerId} has no access service requiring all of role providers {RoleProviderIds}, using individual services",
            customerServices.FirstOrDefault()?.Customer, providers);
        return providers.Select(p => FindService(customerServices, [p]));
    }

    /// <summary>
    /// Find the service, not requiring all its providers, whose providers exactly match <paramref name="providers"/>, else the smallest service that
    /// contains them all (tie broken by name), else null
    /// </summary>
    private static AccessService? FindService(List<AccessService> customerServices, IReadOnlyCollection<Guid> providers)
        => customerServices
            .Where(s => !s.RequireAll && providers.All(p => s.RoleProviders.Any(rp => rp.Id == p)))
            .OrderBy(s => s.RoleProviders.Count)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .FirstOrDefault();
}