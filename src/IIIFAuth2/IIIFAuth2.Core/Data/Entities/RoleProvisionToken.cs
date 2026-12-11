namespace IIIFAuth2.Core.Data.Entities;

/// <summary>
/// Records single user correlation token for role provisioning.
/// Used when asking user to carry out a 'significant gesture' to allow us to issue a cookie or as a temporary nonce
/// value when posting to identify providers.
/// </summary>
public class RoleProvisionToken : IHaveCustomer
{
    /// <summary>
    /// The generated single-use token
    /// </summary>
    public string Id { get; set; } = null!;
    
    /// <summary>
    /// Marker of whether this token has been posted back already
    /// </summary>
    public bool Used { get; set; }
    
    /// <summary>
    /// The list of roles that this token is for, if known
    /// </summary>
    public List<string> Roles { get; set; } = new();
    
    public DateTime Created { get; set; }
    
    public int Customer { get; set; }

    public string Origin { get; set; } = null!;

    /// <summary>
    /// The role-provider granting <see cref="Roles"/>, recorded on the session when the token is used. Null for tokens
    /// issued before this was recorded
    /// </summary>
    public Guid? RoleProviderId { get; set; }

    /// <summary>
    /// For OIDC state, the access service sign-in started from. The callback URL is per role-provider so doesn't
    /// identify it. Null for tokens issued before this was recorded, and for tokens granting roles
    /// </summary>
    public Guid? AccessServiceId { get; set; }
    
    /// <summary>
    /// For optimistic-concurrency, see https://www.npgsql.org/efcore/modeling/concurrency.html
    /// </summary>
    public uint Version { get; set; }
}