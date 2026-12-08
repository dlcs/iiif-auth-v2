using IIIFAuth2.Core.Data.Entities;

namespace IIIFAuth2.Core.Models.Domain;

/// <summary>
/// Maintain the roles granted to a <see cref="SessionUser"/> by each role-provider
/// </summary>
public static class SessionUserX
{
    /// <summary>
    /// Replace the roles granted by <paramref name="roleProviderId"/> with <paramref name="roles"/>, e.g. a different
    /// user signing in with the same identity provider replaces the previous user's roles from it. Roles granted by
    /// other providers are kept
    /// </summary>
    public static void SetProviderRoles(this SessionUser session, Guid roleProviderId,
        IReadOnlyCollection<string> roles)
    {
        session.ProviderRoles = new Dictionary<Guid, List<string>>(session.ProviderRoles)
        {
            [roleProviderId] = roles.Distinct().ToList()
        };
        session.Roles = UnionOfProviderRoles(session);
    }

    /// <summary>
    /// Remove the roles granted by <paramref name="roleProviderIds"/>. A role also granted by another provider is kept
    /// </summary>
    /// <remarks>
    /// Roles of a session created before grants were recorded belong to no provider, so they go on any change
    /// </remarks>
    public static void RemoveProviderRoles(this SessionUser session, IReadOnlyCollection<Guid> roleProviderIds)
    {
        session.ProviderRoles = session.ProviderRoles
            .Where(kvp => !roleProviderIds.Contains(kvp.Key))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        session.Roles = UnionOfProviderRoles(session);
    }

    /// <summary>
    /// Whether <paramref name="roleProviderId"/> has granted roles to this session
    /// </summary>
    public static bool HasGrantFrom(this SessionUser session, Guid roleProviderId)
        => session.ProviderRoles.ContainsKey(roleProviderId);

    private static List<string> UnionOfProviderRoles(SessionUser session)
        => session.ProviderRoles.Values.SelectMany(r => r).Distinct().ToList();
}
