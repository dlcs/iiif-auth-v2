namespace IIIFAuth2.Core.Data;

public static class CacheKeys
{
    public static string Customer(int customerId) => $"c:{customerId}";
    
    public static string AuthAspect(string aspectValue, string? origin = null) => $"aa:{aspectValue}:{origin}";

    public static string SessionAppointments(Guid sessionUserId) => $"sa:{sessionUserId}";
    
    public static readonly string AccessService = "accessServices";

    public static readonly string Roles = "roles";

    public static readonly string RoleProviders = "roleProviders";

    public static readonly string CookieDomains = "cookieDomains";
}