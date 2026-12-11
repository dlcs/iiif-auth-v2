using System.Linq.Expressions;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Z.EntityFramework.Plus;

namespace IIIFAuth2.API.Infrastructure.Auth;

/// <summary>
/// Find a customer's access service from the cached records, else the database. Combined services are created by
/// /services/, possibly on another instance whose in-process cache this doesn't share
/// </summary>
internal static class AccessServiceLookup
{
    public static Task<AccessService?> GetByName(AuthServicesContext dbContext, int customerId, string name)
    {
        var lowerName = name.ToLowerInvariant();
        return Get(dbContext, customerId, s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase),
            s => s.Customer == customerId && s.Name.ToLower() == lowerName);
    }

    public static Task<AccessService?> GetById(AuthServicesContext dbContext, int customerId, Guid id)
        => Get(dbContext, customerId, s => s.Id == id, s => s.Customer == customerId && s.Id == id);

    private static async Task<AccessService?> Get(AuthServicesContext dbContext, int customerId,
        Func<AccessService, bool> match, Expression<Func<AccessService, bool>> dbMatch)
    {
        var cached = (await dbContext.AccessServices.GetCachedCustomerRecords(customerId, CacheKeys.AccessService))
            .FirstOrDefault(match);
        if (cached != null) return cached;

        var accessService = await dbContext.AccessServices.AsNoTracking().FirstOrDefaultAsync(dbMatch);
        if (accessService != null) QueryCacheManager.ExpireTag(CacheKeys.Customer(customerId));
        return accessService;
    }
}
