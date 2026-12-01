using IIIFAuth2.API.Utils;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using LazyCache;
using Microsoft.EntityFrameworkCore;
using Z.EntityFramework.Plus;

namespace IIIFAuth2.API.Infrastructure.Auth;

/// <summary>
/// Service for handling logging user out and cleaning up session
/// </summary>
public class SessionCleaner : SessionManagerBase
{
    private readonly IAppCache appCache;

    public SessionCleaner(
        AuthServicesContext dbContext,
        AuthAspectManager authAspectManager,
        IAppCache appCache,
        ILogger<SessionManagementService> logger) : base(dbContext, authAspectManager, logger)
    {
        this.appCache = appCache;
    }
    
    /// <summary>
    /// Log the user out of an access service: remove the roles granted by its role-provider, and the session's
    /// appointments from it. Roles and appointments from other providers are kept, unless nothing is left, in which
    /// case the session is expired and the cookie removed
    /// </summary>
    public async Task<bool> LogoutUser(int customerId, string accessServiceName, CancellationToken cancellationToken)
    {
        var sessionUser = await GetCurrentSession(customerId, null, cancellationToken);
        if (sessionUser == null) return false;

        var providerIds = await GetRoleProviderIds(customerId, accessServiceName);
        if (providerIds == null) return false;

        Logger.LogDebug("Logging session {SessionUserId} for {CustomerId} out of {AccessServiceName}", sessionUser.Id,
            customerId, accessServiceName);
        
        sessionUser.RemoveProviderRoles(providerIds);
        var appointmentsLeft = await RemoveAppointments(sessionUser, providerIds, cancellationToken);
        var nothingLeft = sessionUser.ProviderRoles.Count == 0 && !appointmentsLeft;
        var saveSuccess = nothingLeft
            ? await ExpireSessionInDatabase(sessionUser, cancellationToken)
            : await SaveChanges(sessionUser, cancellationToken);

        QueryCacheManager.ExpireTag(CacheKeys.SessionAppointments(sessionUser.Id));
        InvalidateCache(appCache, sessionUser);

        if (nothingLeft) await AuthAspectManager.RemoveCookieFromResponse(sessionUser.Customer);
        return saveSuccess;
    }

    private async Task<Guid[]?> GetRoleProviderIds(int customerId, string accessServiceName)
    {
        var accessService = (await DbContext.AccessServices.GetCachedCustomerRecords(customerId, CacheKeys.AccessService))
            .SingleOrDefault(s => s.Name.Equals(accessServiceName, StringComparison.OrdinalIgnoreCase));
        if (accessService == null || accessService.RoleProviders.Count == 0)
        {
            Logger.LogDebug("Logout of {CustomerId}:{AccessServiceName} but it has no role-provider", customerId,
                accessServiceName);
            return null;
        }
        
        // Every provider the service offers
        return accessService.RoleProviders.Select(p => p.Id).ToArray();
    }
    
    /// <returns>true if the session still holds appointments from other providers</returns>
    private async Task<bool> RemoveAppointments(SessionUser sessionUser, Guid[] providerIds,
        CancellationToken cancellationToken)
    {
        // Get all appointments
        var sessionAppointments = await DbContext.SessionAppointments
            .Where(sa => sa.SessionUserId == sessionUser.Id)
            .Select(sa => new { SessionAppointment = sa, sa.Appointment.RoleProviderId })
            .ToListAsync(cancellationToken);

        var removed = sessionAppointments.Where(sa => providerIds.Contains(sa.RoleProviderId)).ToList();
        DbContext.SessionAppointments.RemoveRange(removed.Select(sa => sa.SessionAppointment));
        return removed.Count < sessionAppointments.Count;
    }

    private async Task<bool> SaveChanges(SessionUser sessionUser, CancellationToken cancellationToken)
    {
        try
        {
            await DbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error saving logged out SessionUser object {SessionUserId} for {CustomerId}",
                sessionUser.Id, sessionUser.Customer);
            return false;
        }
    }

    private async Task<bool> ExpireSessionInDatabase(SessionUser sessionUser, CancellationToken cancellationToken)
    {
        try
        {
            sessionUser.LastChecked = DateTime.UtcNow;
            sessionUser.Expires = DateTime.UtcNow.AddSeconds(-10);
            await DbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error saving expired SessionUser object {SessionUserId} for {CustomerId}",
                sessionUser.Id, sessionUser.Customer);
            return false;
        }
    }
}