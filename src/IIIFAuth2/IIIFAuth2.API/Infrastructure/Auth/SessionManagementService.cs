using System.Linq.Expressions;
using IIIFAuth2.API.Infrastructure.Auth.Models;
using IIIFAuth2.API.Models.Domain;
using IIIFAuth2.API.Models.Result;
using IIIFAuth2.API.Settings;
using IIIFAuth2.Core.Data;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Domain;
using LazyCache;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Z.EntityFramework.Plus;

namespace IIIFAuth2.API.Infrastructure.Auth;

/// <summary>
/// Service for operations involving session management (creation and validation)
/// </summary>
public class SessionManagementService : SessionManagerBase
{
    private readonly IAppCache appCache;
    private readonly AuthSettings authSettings;

    public SessionManagementService(
        AuthServicesContext dbContext,
        AuthAspectManager authAspectManager,
        IAppCache appCache,
        IOptions<AuthSettings> authSettings,
        ILogger<SessionManagementService> logger): base(dbContext, authAspectManager, logger)
    {
        this.appCache = appCache;
        this.authSettings = authSettings.Value;
    }

    /// <summary>
    /// Create a new RoleProvisionToken for specified roles + customer, recording the role-provider granting them, or
    /// for OIDC state the provider and access service sign-in started with
    /// </summary>
    public async Task<string> CreateRoleProvisionToken(int customerId, IReadOnlyCollection<string> roles, string origin,
        Guid? roleProviderId, Guid? accessServiceId, CancellationToken cancellationToken)
    {
        var time = DateTime.UtcNow;
        var token = new RoleProvisionToken
        {
            Id = ExpiringToken.GenerateNewToken(time),
            Created = time,
            Customer = customerId,
            Roles = roles.ToList(),
            Used = false,
            Origin = origin,
            RoleProviderId = roleProviderId,
            AccessServiceId = accessServiceId,
        };

        await DbContext.RoleProvisionTokens.AddAsync(token, cancellationToken);
        await SaveChangesWithRowCountCheck("Create role-provision", cancellationToken: cancellationToken);
       
        return token.Id;
    }

    /// <summary>
    /// Grant roles from role-provider to the user's current session, if there is a valid session for customer +
    /// origin, replacing any roles that provider granted before. Otherwise a new session is created. Issues cookie.
    /// </summary>
    public Task<SessionUser> GrantRoles(int customerId, Guid roleProviderId, IReadOnlyCollection<string> roles,
        string origin, CancellationToken cancellationToken)
        => GrantRolesAndIssueCookie(customerId, roleProviderId, roles, origin, "Grant roles to session-user", 1,
            cancellationToken);

    /// <summary>
    /// Add appointment to the user's current session, if there is a valid session for customer + origin. Otherwise a
    /// new session, with no roles, is created for the appointment. Cookie is issued in both cases.
    /// </summary>
    public async Task<SessionUser> AddAppointmentToSession(int customerId, Guid appointmentId, string origin,
        CancellationToken cancellationToken)
    {
        var session = await GetCurrentSession(customerId, origin, cancellationToken);
        if (session != null)
        {
            var alreadyHeld = await DbContext.SessionAppointments.AnyAsync(
                sa => sa.SessionUserId == session.Id && sa.AppointmentId == appointmentId, cancellationToken);
            if (!alreadyHeld)
            {
                DbContext.SessionAppointments.Add(new SessionAppointment
                    { SessionUserId = session.Id, AppointmentId = appointmentId });
                await SaveChangesWithRowCountCheck("Add appointment to session",
                    cancellationToken: cancellationToken);
                QueryCacheManager.ExpireTag(CacheKeys.SessionAppointments(session.Id));
            }

            Logger.LogDebug("Added appointment {AppointmentId} to existing session {SessionId}", appointmentId,
                session.Id);
            await AuthAspectManager.IssueCookie(session);
            return session;
        }

        const int expectedRowCount = 2;
        return await CreateSessionAndIssueCookie(customerId, [], origin, "Create session for appointment",
            expectedRowCount, cancellationToken, appointmentId);
    }

    /// <summary>
    /// Validate the provided roleProvisionToken - this will validate whether it has timed out or been used.
    /// </summary>
    public async Task<ResultStatus<RoleProvisionToken>> TryGetValidToken(string roleProvisionToken,
        CancellationToken cancellationToken)
    {
        try
        {
            const int tokenValidForSecs = 900;
            var token =
                await TryGetValidUnusedRoleProvisionToken(roleProvisionToken, tokenValidForSecs, cancellationToken);
            if (token == null) return ResultStatus<RoleProvisionToken>.Unsuccessful();

            await SaveChangesWithRowCountCheck("Mark token as used", cancellationToken: cancellationToken);
            Logger.LogDebug("Successfully marked token as used: {Token}", roleProvisionToken);
            return ResultStatus<RoleProvisionToken>.Successful(token);
        }
        catch (DbUpdateConcurrencyException dbEx)
        {
            Logger.LogError(dbEx, "Concurrency failure marking token {Token} as used", roleProvisionToken);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unexpected error creating session user from token {Token}", roleProvisionToken);
        }

        return ResultStatus<RoleProvisionToken>.Unsuccessful();
    }

    /// <summary>
    /// Attempt to grant the provided token's roles, creating a session if there isn't one, and return the token. This
    /// can fail if token has been used, is expired or not known
    /// </summary>
    public async Task<ResultStatus<RoleProvisionToken>> TryCreateSessionFromToken(string roleProvisionToken,
        CancellationToken cancellationToken)
    {
        try
        {
            var token =
                await TryGetValidUnusedRoleProvisionToken(roleProvisionToken, cancellationToken: cancellationToken);
            if (token == null) return ResultStatus<RoleProvisionToken>.Unsuccessful();

            // session + token
            const int expectedRowCount = 2;
            await GrantRolesAndIssueCookie(token.Customer, token.RoleProviderId, token.Roles,
                token.Origin, "Grant roles from token", expectedRowCount, cancellationToken);
            Logger.LogDebug("Successfully created Session for token: {Token}", roleProvisionToken);
            return ResultStatus<RoleProvisionToken>.Successful(token);
        }
        catch (DbUpdateConcurrencyException dbEx)
        {
            Logger.LogError(dbEx, "Concurrency failure marking token {Token} as used", roleProvisionToken);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unexpected error creating session user from token {Token}", roleProvisionToken);
        }
        
        return ResultStatus<RoleProvisionToken>.Unsuccessful();
    }

    /// <summary>
    /// Attempt to load <see cref="SessionUser"/> for provided CookieId. If found it may have expiry extended in
    /// database and will issue cookie
    /// </summary>
    public async Task<TryGetSessionResponse> TryGetSessionUserForCookie(int customerId, string? origin, CancellationToken cancellationToken)
    {
        if (!TryGetCookieId(customerId, out var cookieId, out var status))
            return new TryGetSessionResponse(status.Value);

        var findSessionResponse = await GetRefreshedSession(
            su => su.CookieId == cookieId && su.Customer == customerId,
            customerId,
            cookieId,
            origin,
            cancellationToken);

        return findSessionResponse;
    }

    /// <summary>
    /// Attempt to load <see cref="SessionUser"/> for provided access-token. If found it may have expiry extended in
    /// database and will issue cookie
    /// </summary>
    public async Task<TryGetSessionResponse> TryGetSessionUserForAccessToken(int customerId,
        CancellationToken cancellationToken)
    {
        var accessToken = AuthAspectManager.GetAccessToken();
        if (string.IsNullOrEmpty(accessToken))
        {
            Logger.LogDebug("Attempt to get session for customer {CustomerId} access-token but none found", customerId);
            return new TryGetSessionResponse(GetSessionStatus.MissingCredentials);
        }

        var findSessionResponse = await GetRefreshedSession(
            su => su.AccessToken == accessToken && su.Customer == customerId,
            customerId,
            accessToken,
            cancellationToken: cancellationToken);

        return findSessionResponse;
    }
    
    /// <summary>
    /// Try and get <see cref="RoleProvisionToken"/> with specified Id. Value only returned if token hasn't expired and
    /// is unused.
    /// Returned token will have been marked as used but not saved to backing store.
    /// </summary>
    private async Task<RoleProvisionToken?> TryGetValidUnusedRoleProvisionToken(string roleProvisionToken,
        int validForSecs = 300, CancellationToken cancellationToken = default)
    {
        if (ExpiringToken.HasExpired(roleProvisionToken, validForSecs))
        {
            Logger.LogInformation("Received an invalid or expired token: {Token}", roleProvisionToken);
            return null;
        }

        var token = await DbContext.RoleProvisionTokens.SingleOrDefaultAsync(r => r.Id == roleProvisionToken,
            cancellationToken);
        if (token == null)
        {
            Logger.LogWarning("Received a valid, unexpired token that could not be found in db: {Token}",
                roleProvisionToken);
            return null;
        }

        if (token.Used)
        {
            Logger.LogDebug("Received a used token: {Token}", roleProvisionToken);
            return null;
        }

        token.Used = true;
        return token;
    }

    private async Task<SessionUser> CreateAndAddSessionUser(int customerId, IReadOnlyCollection<string> roles, 
        string origin, CancellationToken cancellationToken)
    {
        var sessionUser = new SessionUser
        {
            Created = DateTime.UtcNow,
            LastChecked = DateTime.UtcNow,
            Expires = DateTime.UtcNow.AddSeconds(authSettings.SessionTtl),
            AccessToken = Guid.NewGuid().ToString("N"),
            Roles = roles.ToList(),
            Customer = customerId,
            CookieId = Guid.NewGuid().ToString(),
            Origin = origin
        };
        await DbContext.SessionUsers.AddAsync(sessionUser, cancellationToken);
        return sessionUser;
    }

    /// <summary>
    /// Record roles granted by role-provider on the current session for customer + origin and extend it, or create a
    /// new session if there's none. A null provider (tokens issued before providers were recorded) always creates a
    /// new session, as before
    /// </summary>
    private async Task<SessionUser> GrantRolesAndIssueCookie(int customerId, Guid? roleProviderId,
        IReadOnlyCollection<string> roles, string origin, string operation, int expectedRowCount,
        CancellationToken cancellationToken)
    {
        var session = roleProviderId.HasValue ? await GetCurrentSession(customerId, origin, cancellationToken) : null;
        if (session == null)
        {
            session = await CreateAndAddSessionUser(customerId, roles, origin, cancellationToken);
            if (roleProviderId.HasValue) session.SetProviderRoles(roleProviderId.Value, roles);
            await SaveChangesWithRowCountCheck(operation, expectedRowCount, cancellationToken: cancellationToken);
        }
        else
        {
            session.SetProviderRoles(roleProviderId!.Value, roles);
            session.LastChecked = DateTime.UtcNow;
            session.Expires = DateTime.UtcNow.AddSeconds(authSettings.SessionTtl);
            await SaveChangesWithRowCountCheck(operation, expectedRowCount, cancellationToken: cancellationToken);
            InvalidateCache(appCache, session);
            Logger.LogDebug("Granted roles from role-provider {RoleProviderId} to existing session {SessionId}",
                roleProviderId, session.Id);
        }

        await AuthAspectManager.IssueCookie(session);
        return session;
    }

    private async Task<SessionUser> CreateSessionAndIssueCookie(int customerId, IReadOnlyCollection<string> roles,
        string origin, string operation, int expectedRowCount, CancellationToken cancellationToken,
        Guid? appointmentId = null)
    {
        var sessionUser = await CreateAndAddSessionUser(customerId, roles, origin, cancellationToken);
        if (appointmentId.HasValue)
        {
            sessionUser.SessionAppointments.Add(new SessionAppointment { AppointmentId = appointmentId.Value });
        }
        await SaveChangesWithRowCountCheck(operation, expectedRowCount, cancellationToken: cancellationToken);

        await AuthAspectManager.IssueCookie(sessionUser);
        return sessionUser;
    }

    /// <summary>
    /// Ids of the role-providers whose roles or appointments are held by the valid session of the current cookie, for
    /// customer + origin. Used to show which steps of an access service requiring all of its providers are done
    /// </summary>
    public async Task<HashSet<Guid>> GetCurrentSessionRoleProviderIds(int customerId, string origin,
        CancellationToken cancellationToken)
    {
        var session = await GetCurrentSession(customerId, origin, cancellationToken);
        if (session == null) return [];

        var now = DateTime.UtcNow;
        var appointmentProviders = await DbContext.SessionAppointments.AsNoTracking()
            .Where(sa => sa.SessionUserId == session.Id && sa.Appointment.End > now)
            .Select(sa => sa.Appointment.RoleProviderId)
            .ToListAsync(cancellationToken);
        return appointmentProviders.Concat(session.ProviderRoles.Keys).ToHashSet();
    }

    private async Task SaveChangesWithRowCountCheck(string operation, int expectedCount = 1,
        CancellationToken cancellationToken = default)
    {
        var rows = await DbContext.SaveChangesAsync(cancellationToken);
        if (rows != expectedCount)
        {
            Logger.LogError(
                "Unexpected database rows written committing '{Message}', expected {ExpectedCount} but got {ActualCount}",
                operation, expectedCount, rows);
            throw new ApplicationException($"Error committing {operation}");
        }
    }
    
    private async Task<TryGetSessionResponse> GetRefreshedSession(
        Expression<Func<SessionUser, bool>> predicate,
        int customerId,
        string aspectValue,
        string? origin = null,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = CacheKeys.AuthAspect(aspectValue, origin);
        return await appCache.GetOrAddAsync(cacheKey, async entry =>
        {
            Logger.LogTrace("Refreshing cached session for {AuthAspect} for {CustomerId}", aspectValue, customerId);
            var tryGetSessionResponse =
                await GetRefreshedSessionInternal(predicate, customerId, aspectValue, origin, cancellationToken);

            if (tryGetSessionResponse.IsSuccessWithSession())
            {
                // Cache successful checks until just before next check time - overwriting default
                var lastChecked = tryGetSessionResponse.SessionUser!.LastChecked ?? DateTime.UtcNow;
                var entryAbsoluteExpiration = lastChecked.AddSeconds(authSettings.RefreshThreshold * 0.9);
                Logger.LogTrace("{AuthAspect} for {CustomerId} successfully fetched, caching until {CacheExpiry}",
                    aspectValue, customerId, entryAbsoluteExpiration);
                entry.AbsoluteExpiration = entryAbsoluteExpiration;
            }

            return tryGetSessionResponse;

        }, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(2) });
    }

    private async Task<TryGetSessionResponse> GetRefreshedSessionInternal(
        Expression<Func<SessionUser, bool>> predicate,
        int customerId,
        string aspectValue,
        string? origin = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var tryGetSessionResponse = await GetSessionUser(predicate, customerId, aspectValue, origin, cancellationToken);

            if (!tryGetSessionResponse.IsSuccessWithSession()) return tryGetSessionResponse;

            var session = tryGetSessionResponse.SessionUser!;
            
            // Token has never been checked, or was last checked in the past and threshold has passed
            if (!session.LastChecked.HasValue ||
                session.LastChecked.Value.AddSeconds(authSettings.RefreshThreshold) < DateTime.UtcNow)
            {
                Logger.LogDebug("Extending session {SessionId}", session.Id);
                session.LastChecked = DateTime.UtcNow;
                session.Expires = DateTime.UtcNow.AddSeconds(authSettings.SessionTtl);
                await SaveChangesWithRowCountCheck("Extend user session", cancellationToken: cancellationToken);
            }

            // Re-issue the cookie to extend ttl
            await AuthAspectManager.IssueCookie(session);
            return new TryGetSessionResponse(GetSessionStatus.Success, session);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unexpected error getting refresh token");
            return new TryGetSessionResponse(GetSessionStatus.UnknownError);
        }
    }
}