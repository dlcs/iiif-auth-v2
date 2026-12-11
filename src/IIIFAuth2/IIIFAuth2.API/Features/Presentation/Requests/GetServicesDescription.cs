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

        var accessServices = GetAccessServices(request.Roles, customerRoles, customerServices);
        if (accessServices.Count == 0) return IIIFResourceResponse.NotFound("Requested roles not found");

        try
        {
            var probeService = accessServices.ToProbeService(urlPathProvider, request.DeliverableId,
                apiSettings.UseGenericLocationWording);
            return IIIFResourceResponse.Success(probeService);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error building IIIF services description for {@Request}", request);
            return IIIFResourceResponse.Failure("Error building IIIF services description");
        }
    }

    /// <summary>
    /// Get access services for the requested role entries. Each OR entry gets its own service, as any one of them grants
    /// access, ordered external, interactive then clickthrough (some clients only use the first 'active' service):
    ///  * external - one per IpRestriction provider, for entries made entirely of IP roles
    ///  * an AND entry of several other providers - the service offering exactly those, whose steps the user must all
    ///    complete. IP roles are folded in, as location can't be gained by the user. Interactive
    ///  * an entry of one other provider - that provider's own service. Clickthrough or interactive
    /// </summary>
    private List<AccessService> GetAccessServices(IReadOnlyList<RoleEntry> entries, IEnumerable<Role> customerRoles,
        List<AccessService> customerServices)
    {
        var roleProviderIds = customerRoles.ToDictionary(r => r.Id, r => r.RoleProviderId);
        // providers offered by no service are irrelevant here, so types come from the services' providers
        var providerTypes = customerServices
            .SelectMany(s => s.RoleProviders)
            .DistinctBy(p => p.Id)
            .ToDictionary(p => p.Id,
                p => p.Configuration.GetConfigurationOrDefault(RoleProviderConfiguration.DefaultKey)?.Config);

        var external = new List<AccessService?>();
        var interactive = new List<AccessService?>();
        var clickthrough = new List<AccessService?>();
        foreach (var entry in entries)
        {
            var resolved = entry.Roles
                .Where(roleProviderIds.ContainsKey)
                .Select(r => roleProviderIds[r])
                .Where(providerTypes.ContainsKey)
                .ToList();
            var providers = resolved.Distinct().ToList();
            if (providers.Count == 0) continue;

            var gainable = providers.Where(p => providerTypes[p] != RoleProviderType.IpRestriction).ToList();
            switch (gainable)
            {
                case [] when resolved.Count == entry.Roles.Count:
                    external.AddRange(providers.Select(p => FindService(customerServices, [p])));
                    break;
                case []:
                    // IP roles with a role that isn't known, location alone doesn't grant access
                    break;
                case [var single] when providerTypes[single] == RoleProviderType.Clickthrough:
                    clickthrough.Add(FindService(customerServices, gainable));
                    break;
                case [_]:
                    interactive.Add(FindService(customerServices, gainable));
                    break;
                default:
                    interactive.AddRange(FindCombinedServices(customerServices, gainable));
                    break;
            }
        }

        return external.Concat(interactive).Concat(clickthrough)
            .OfType<AccessService>()
            .DistinctBy(s => s.Id)
            .ToList();
    }

    /// <summary>
    /// Find the service offering exactly <paramref name="providers"/>, for an AND entry
    /// </summary>
    private IEnumerable<AccessService?> FindCombinedServices(List<AccessService> customerServices,
        List<Guid> providers)
    {
        var service = FindService(customerServices, providers);
        if (service != null) return [service];

        // shortcut: until combined services are created when missing, fall back to each provider's own service
        logger.LogError(
            "Customer {CustomerId} has no access service offering exactly role providers {RoleProviderIds}, using individual services",
            customerServices.FirstOrDefault()?.Customer, providers);
        return providers.Select(p => FindService(customerServices, [p]));
    }

    /// <summary>
    /// Find the service whose providers exactly match <paramref name="providers"/>, else null
    /// </summary>
    private static AccessService? FindService(List<AccessService> customerServices, IReadOnlyCollection<Guid> providers)
        => customerServices.FirstOrDefault(s =>
            s.RoleProviders.Count == providers.Count && providers.All(p => s.RoleProviders.Any(rp => rp.Id == p)));
}
