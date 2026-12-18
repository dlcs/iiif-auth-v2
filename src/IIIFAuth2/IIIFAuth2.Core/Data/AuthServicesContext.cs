#nullable disable

using IIIF.Presentation.V3.Strings;
using IIIFAuth2.Core.Data.Converters;
using IIIFAuth2.Core.Data.Entities;
using IIIFAuth2.Core.Models.Converters;
using IIIFAuth2.Core.Models.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

// ReSharper disable ClassNeverInstantiated.Global

namespace IIIFAuth2.Core.Data;

public class AuthServicesContext : DbContext
{
    public DbSet<RoleProvider> RoleProviders { get; set; }
    public DbSet<Role> Roles { get; set; }
    public DbSet<AccessService> AccessServices { get; set; }
    public DbSet<AccessServiceRoleProvider> AccessServiceRoleProviders { get; set; }
    public DbSet<SessionUser> SessionUsers { get; set; }
    public DbSet<CustomerCookieDomain> CustomerCookieDomains { get; set; }
    
    public DbSet<RoleProvisionToken> RoleProvisionTokens { get; set; }
    public DbSet<Appointment> Appointments { get; set; }
    public DbSet<SessionAppointment> SessionAppointments { get; set; }

    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        NullValueHandling = NullValueHandling.Ignore,
        Formatting = Formatting.None,
        Converters = new List<JsonConverter> { new RoleProviderConverter() }
    };
    
    public AuthServicesContext(DbContextOptions<AuthServicesContext> options) : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder
            .Properties<LanguageMap>()
            .HaveConversion<LanguageMapConverter, LanguageMapComparer>();
        
        configurationBuilder
            .Properties<List<string>>()
            .HaveConversion<StringListConverter, StringListComparer>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Role>(builder =>
        {
            builder.HasKey(r => new { r.Id, r.Customer });

            builder
                .HasOne<RoleProvider>()
                .WithMany()
                .HasForeignKey(r => r.RoleProviderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AccessService>(builder =>
        {
            builder
                .HasMany(s => s.RoleProviders)
                .WithMany(rp => rp.AccessServices)
                .UsingEntity<AccessServiceRoleProvider>(
                    r => r.HasOne<RoleProvider>().WithMany().HasForeignKey(j => j.RoleProviderId),
                    l => l.HasOne<AccessService>().WithMany(s => s.RoleProviderLinks).HasForeignKey(j => j.AccessServiceId),
                    j => j.HasKey(x => new { x.AccessServiceId, x.RoleProviderId }));

            builder
                .HasIndex(s => new { s.Customer, s.Name })
                .IsUnique();
        });
        modelBuilder.Entity<AccessService>().Navigation(s => s.RoleProviders).AutoInclude();
        modelBuilder.Entity<AccessService>().Navigation(s => s.RoleProviderLinks).AutoInclude();

        modelBuilder
            .Entity<RoleProvider>()
            .HasIndex(p => new { p.Customer, p.Name })
            .IsUnique();

        modelBuilder
            .Entity<RoleProvider>()
            .Property(p => p.Configuration)
            .HasColumnType("jsonb")
            .HasConversion(
                modelValue => JsonConvert.SerializeObject(modelValue, JsonSettings),
                dbValue => JsonConvert.DeserializeObject<RoleProviderConfiguration>(dbValue, JsonSettings),
                new ValueComparer<RoleProviderConfiguration>(
                    (c1, c2) => c1.SequenceEqual(c2),
                    c => c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c));
        
        modelBuilder.Entity<SessionUser>(builder =>
        {
            builder
                .Property(su => su.Created)
                .HasDefaultValueSql("now()");

            builder
                .Property(su => su.ProviderRoles)
                .HasColumnType("jsonb")
                .HasDefaultValueSql("'{}'::jsonb")
                .HasConversion(
                    modelValue => JsonConvert.SerializeObject(modelValue, JsonSettings),
                    dbValue => JsonConvert.DeserializeObject<Dictionary<Guid, List<string>>>(dbValue, JsonSettings) ??
                               new Dictionary<Guid, List<string>>(),
                    new ValueComparer<Dictionary<Guid, List<string>>>(
                        (d1, d2) => JsonConvert.SerializeObject(d1, JsonSettings) == JsonConvert.SerializeObject(d2, JsonSettings),
                        d => JsonConvert.SerializeObject(d, JsonSettings).GetHashCode(),
                        d => JsonConvert.DeserializeObject<Dictionary<Guid, List<string>>>(
                            JsonConvert.SerializeObject(d, JsonSettings), JsonSettings)));
        });
        
        modelBuilder.Entity<Appointment>(builder =>
        {
            builder
                .Property(a => a.AssetPatterns)
                .HasColumnType("jsonb")
                .HasConversion(
                    modelValue => JsonConvert.SerializeObject(modelValue, JsonSettings),
                    dbValue => JsonConvert.DeserializeObject<AssetPatterns>(dbValue, JsonSettings) ?? new AssetPatterns(),
                    new ValueComparer<AssetPatterns>(
                        (p1, p2) => JsonConvert.SerializeObject(p1, JsonSettings) == JsonConvert.SerializeObject(p2, JsonSettings),
                        p => JsonConvert.SerializeObject(p, JsonSettings).GetHashCode(),
                        p => JsonConvert.DeserializeObject<AssetPatterns>(JsonConvert.SerializeObject(p, JsonSettings), JsonSettings)));

            builder
                .Property(a => a.Created)
                .HasDefaultValueSql("now()");

            builder
                .HasIndex(a => new { a.Customer, a.Token })
                .IsUnique();
        });

        modelBuilder.Entity<SessionAppointment>(builder =>
        {
            builder.HasKey(sa => new { sa.SessionUserId, sa.AppointmentId });

            builder
                .HasOne(sa => sa.SessionUser)
                .WithMany(su => su.SessionAppointments)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RoleProvisionToken>()
            .Property(b => b.Version)
            .IsRowVersion();

        modelBuilder.Entity<CustomerCookieDomain>()
            .Property(p => p.Customer)
            .ValueGeneratedNever();
            
        modelBuilder.Entity<CustomerCookieDomain>()
            .HasKey(p => p.Customer);
    }
}