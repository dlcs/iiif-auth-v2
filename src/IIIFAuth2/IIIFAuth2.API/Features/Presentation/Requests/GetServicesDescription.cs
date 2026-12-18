using IIIFAuth2.API.Infrastructure.Web;
using IIIFAuth2.API.Models.Converters;
using IIIFAuth2.API.Models.Domain;
using IIIFAuth2.API.Models.Result;
using IIIFAuth2.API.Settings;
using IIIFAuth2.API.Utils;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using IIIF.Presentation.V3.Strings;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Z.EntityFramework.Plus;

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

        var accessServices = await GetAccessServices(customerId, request.Roles, customerRoles, customerServices,
            cancellationToken);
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
    ///  * external - for entries of one IpRestriction provider. Entries needing several locations are ignored
    ///  * an AND entry of several other providers - the service offering exactly those, whose steps the user must all
    ///    complete, created if there isn't one. IP roles are folded in, as location can't be gained by the user.
    ///    Interactive
    ///  * an entry of one other provider - that provider's own service. Clickthrough or interactive
    /// </summary>
    private async Task<List<AccessService>> GetAccessServices(int customerId, IReadOnlyList<RoleEntry> entries,
        IEnumerable<Role> customerRoles, List<AccessService> customerServices, CancellationToken cancellationToken)
    {
        var roleProviderIds = customerRoles.ToDictionary(r => r.Id, r => r.RoleProviderId);
        // providers offered by no service are irrelevant here, so types come from the services' providers
        var providerTypes = customerServices
            .SelectMany(s => s.RoleProviders)
            .DistinctBy(p => p.Id)
            .ToDictionary(p => p.Id,
                p => p.Configuration.GetConfigurationOrDefault(RoleProviderConfiguration.DefaultKey)?.Config);

        var canCreate = true;
        var external = new List<AccessService?>();
        var interactive = new List<AccessService?>();
        var clickthrough = new List<AccessService?>();
        foreach (var entry in entries)
        {
            // map each role to provider, drop any the customer doesn't have or doesn't offer
            var resolved = entry.Roles
                .Where(roleProviderIds.ContainsKey)
                .Select(r => roleProviderIds[r])
                .Where(providerTypes.ContainsKey)
                .ToList();
            if (resolved.Count != entry.Roles.Count)
            {
                // a role that isn't known, or whose provider no service offers, can't be gained so the entry can't
                logger.LogDebug("Customer {CustomerId} role entry {RoleEntry} has roles that can't be gained",
                    customerId, string.Join("+", entry.Roles));
                continue;
            }

            var providers = resolved.Distinct().ToList();
            var gainable = providers.Where(p => providerTypes[p] != RoleProviderType.IpRestriction).ToList();
            if (providers.Count - gainable.Count > 1)
            {
                // being in several places at once can't be achieved, and their external services would read as OR
                logger.LogWarning("Customer {CustomerId} role entry {RoleEntry} needs several IP locations, ignored",
                    customerId, string.Join("+", entry.Roles));
                continue;
            }

            switch (gainable)
            {
                case []:
                    external.Add(FindService(customerServices, providers));
                    break;
                case [var single] when providerTypes[single] == RoleProviderType.Clickthrough:
                    clickthrough.Add(FindService(customerServices, gainable));
                    break;
                case [_]:
                    interactive.Add(FindService(customerServices, gainable));
                    break;
                default:
                    var (combined, attempted) = await FindCombinedServices(customerId, customerServices, gainable,
                        canCreate, cancellationToken);
                    interactive.AddRange(combined);
                    canCreate &= !attempted;
                    break;
            }
        }

        return external.Concat(interactive).Concat(clickthrough)
            .OfType<AccessService>()
            .DistinctBy(s => s.Id)
            .ToList();
    }

    /// <summary>
    /// Find the service offering exactly <paramref name="providers"/>, for an AND entry, creating it if there isn't one
    /// and <paramref name="canCreate"/>
    /// </summary>
    /// <remarks>
    /// Roles come from the caller, so at most one service is created per request to limit the rows a caller can write
    /// </remarks>
    private async Task<(IEnumerable<AccessService?> Services, bool AttemptedCreate)> FindCombinedServices(int customerId,
        List<AccessService> customerServices, List<Guid> providers, bool canCreate,
        CancellationToken cancellationToken)
    {
        var service = FindService(customerServices, providers);
        if (service != null) return ([service], false);

        try
        {
            service = canCreate
                ? await CreateCombinedService(customerId, customerServices, providers, cancellationToken)
                : null;
            if (service != null) return ([service], true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error creating access service for customer {CustomerId} role providers {RoleProviderIds}",
                customerId, providers);
        }

        logger.LogError(
            "Customer {CustomerId} has no access service offering exactly role providers {RoleProviderIds}, using individual services",
            customerId, providers);
        return (providers.Select(p => FindService(customerServices, [p])), canCreate);
    }

    /// <summary>
    /// Create an 'active' access service offering exactly <paramref name="providers"/>, named after them with generic
    /// wording that can be edited later.
    /// If another request created it first, that service is returned. Null if it can't be created
    /// </summary>
    private async Task<AccessService?> CreateCombinedService(int customerId, List<AccessService> customerServices,
        List<Guid> providers, CancellationToken cancellationToken)
    {
        var roleProviders = customerServices.SelectMany(s => s.RoleProviders)
            .Where(p => providers.Contains(p.Id))
            .DistinctBy(p => p.Id)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var name = GetCombinedName(customerServices, roleProviders);

        var service = new AccessService
        {
            Id = Guid.NewGuid(), Customer = customerId, Name = name, Profile = AccessServiceProfiles.Active,
            Label = new LanguageMap("en", GetCombinedLabel(roleProviders)),
        };
        dbContext.AccessServices.Add(service);
        dbContext.AccessServiceRoleProviders.AddRange(roleProviders.Select(p =>
            new AccessServiceRoleProvider { AccessServiceId = service.Id, RoleProviderId = p.Id }));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Created access service {AccessServiceName} for customer {CustomerId}", name,
                customerId);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // name taken since the services were cached, e.g. by a concurrent request or another instance
            logger.LogInformation("Access service {AccessServiceName} for customer {CustomerId} already exists",
                name, customerId);
        }
        finally
        {
            dbContext.ChangeTracker.Clear();
            QueryCacheManager.ExpireTag(CacheKeys.Customer(customerId));
        }

        var current = await dbContext.AccessServices.AsNoTracking()
            .Where(s => s.Customer == customerId)
            .ToListAsync(cancellationToken);
        return FindService(current, providers);
    }

    /// <summary>
    /// Get name for combined service. Using provider names concatenated with "-and-" (e.g. "appointment-and-entra",
    /// suffixed -2, -3.. if the name is taken)
    /// </summary>
    private static string GetCombinedName(List<AccessService> customerServices, List<RoleProvider> roleProviders)
    {
        var baseName = string.Join("-and-", roleProviders.Select(p => p.Name));
        var takenNames = customerServices.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = baseName;
        for (var suffix = 2; takenNames.Contains(name); suffix++) name = $"{baseName}-{suffix}";
        return name;
    }

    /// <summary>
    /// Generic label from each provider's step, e.g. "Sign in and enter an appointment key"
    /// </summary>
    private static string GetCombinedLabel(IEnumerable<RoleProvider> roleProviders)
    {
        var steps = roleProviders
            .Select(p => p.Configuration.GetConfigurationOrDefault(RoleProviderConfiguration.DefaultKey)?.Config switch
            {
                RoleProviderType.Oidc => "sign in",
                RoleProviderType.Appointment => "enter an appointment key",
                RoleProviderType.Clickthrough => "accept the terms",
                _ => null
            })
            .OfType<string>()
            .Distinct()
            .ToList();
        var label = string.Join(" and ", steps);
        return label.Length == 0 ? "Complete these steps" : char.ToUpperInvariant(label[0]) + label[1..];
    }

    /// <summary>
    /// Find the service whose providers exactly match <paramref name="providers"/> (by name if several do), else null
    /// </summary>
    private static AccessService? FindService(List<AccessService> customerServices, IReadOnlyCollection<Guid> providers)
        => customerServices
            .Where(s => s.RoleProviders.Count == providers.Count &&
                        providers.All(p => s.RoleProviders.Any(rp => rp.Id == p)))
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .FirstOrDefault();
}
