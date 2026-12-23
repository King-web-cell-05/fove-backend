
using fove_backend.Models;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IDataProtectionKeyContext
{
    public DbSet<EmailVerificationCode> EmailVerificationCodes =>
        Set<EmailVerificationCode>();

    /// <summary>The keys that protect login cookies, used online.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<HazardCategory> HazardCategories => Set<HazardCategory>();

    public DbSet<Hazard> Hazards => Set<Hazard>();

    public DbSet<HazardReport> HazardReports => Set<HazardReport>();

    public DbSet<ReportPhoto> ReportPhotos => Set<ReportPhoto>();

    public DbSet<HazardConfirmation> HazardConfirmations => Set<HazardConfirmation>();

    public DbSet<SavedPlace> SavedPlaces => Set<SavedPlace>();

    public DbSet<SavedTrip> SavedTrips => Set<SavedTrip>();

    public DbSet<PushDevice> PushDevices => Set<PushDevice>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        ConfigurePersonal(builder);

        // Application user configuration
        builder.Entity<ApplicationUser>(entity =>
        {
            entity.ToTable("Users");

            entity.Property(user => user.FullName)
                .HasMaxLength(150)
                .IsRequired();
        });

        // Identity table names
        builder.Entity<IdentityRole>(entity =>
        {
            entity.ToTable("Roles");

            // Ids and stamps must stay fixed, otherwise every new migration
            // would try to replace these rows.
            entity.HasData(
                CreateRole("3f0c2a51-6f0e-4a53-9d55-0b6f5b1d7a01", AppRoles.Admin),
                CreateRole("3f0c2a51-6f0e-4a53-9d55-0b6f5b1d7a02", AppRoles.Inspector),
                CreateRole("3f0c2a51-6f0e-4a53-9d55-0b6f5b1d7a03", AppRoles.User));
        });
        builder.Entity<IdentityUserRole<string>>().ToTable("UserRoles");
        builder.Entity<IdentityUserClaim<string>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<string>>().ToTable("UserLogins");
        builder.Entity<IdentityUserToken<string>>().ToTable("UserTokens");
        builder.Entity<IdentityRoleClaim<string>>().ToTable("RoleClaims");

        // Email verification code configuration
        builder.Entity<EmailVerificationCode>(entity =>
        {
            entity.ToTable("EmailVerificationCodes");

            entity.HasKey(code => code.Id);

            entity.Property(code => code.UserId)
                .IsRequired();

            entity.Property(code => code.CodeHash)
                .HasMaxLength(128)
                .IsRequired();

            entity.HasIndex(code => code.UserId);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(code => code.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Hazard configuration. Restrict means the database refuses to delete a
        // category that is still used. SetNull keeps hazard records without a name
        // when someone deletes their account.
        builder.Entity<HazardCategory>(entity =>
        {
            entity.ToTable("HazardCategories");
            entity.Property(category => category.Name).HasMaxLength(80).IsRequired();
            entity.HasIndex(category => category.Name).IsUnique();

            entity.HasData(
                new HazardCategory { Id = 1, Name = "Pothole" },
                new HazardCategory { Id = 2, Name = "Road crack" },
                new HazardCategory { Id = 3, Name = "Damaged road surface" },
                new HazardCategory { Id = 4, Name = "Flooding" },
                new HazardCategory { Id = 5, Name = "Road obstruction" });
        });

        builder.Entity<Hazard>(entity =>
        {
            entity.ToTable("Hazards", table =>
            {
                table.HasCheckConstraint(
                    "CK_Hazards_Latitude", "\"Latitude\" BETWEEN -90 AND 90");
                table.HasCheckConstraint(
                    "CK_Hazards_Longitude", "\"Longitude\" BETWEEN -180 AND 180");
            });

            entity.Property(hazard => hazard.Severity).HasConversion<string>().HasMaxLength(20);
            entity.Property(hazard => hazard.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(hazard => hazard.RoadName).HasMaxLength(200);
            entity.Property(hazard => hazard.State).HasMaxLength(60);

            entity.HasOne(hazard => hazard.Category)
                .WithMany()
                .HasForeignKey(hazard => hazard.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<HazardReport>(entity =>
        {
            entity.ToTable("HazardReports", table =>
            {
                table.HasCheckConstraint(
                    "CK_HazardReports_Latitude", "\"Latitude\" BETWEEN -90 AND 90");
                table.HasCheckConstraint(
                    "CK_HazardReports_Longitude", "\"Longitude\" BETWEEN -180 AND 180");
            });

            entity.Property(report => report.Title).HasMaxLength(120).IsRequired();
            entity.Property(report => report.Description).HasMaxLength(2000).IsRequired();
            entity.Property(report => report.Severity).HasConversion<string>().HasMaxLength(20);

            // Serves "my reports, newest first"
            entity.HasIndex(report => new { report.ReporterId, report.Id });

            // One report per person for each hazard, also when requests arrive together
            entity.HasIndex(report => new { report.HazardId, report.ReporterId }).IsUnique();

            // The same report sent twice, for example after a lost answer
            entity.HasIndex(report => new { report.ReporterId, report.ClientId }).IsUnique();

            entity.HasOne(report => report.Hazard)
                .WithMany(hazard => hazard.Reports)
                .HasForeignKey(report => report.HazardId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(report => report.ReporterId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ReportPhoto>(entity =>
        {
            entity.ToTable("ReportPhotos");

            entity.HasOne<HazardReport>()
                .WithMany(report => report.Photos)
                .HasForeignKey(photo => photo.ReportId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<HazardConfirmation>(entity =>
        {
            entity.ToTable("HazardConfirmations");

            // One answer per person for each hazard
            entity.HasKey(answer => new { answer.HazardId, answer.UserId });

            entity.HasOne<Hazard>()
                .WithMany(hazard => hazard.Confirmations)
                .HasForeignKey(answer => answer.HazardId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(answer => answer.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<HazardStatusChange>(entity =>
        {
            entity.ToTable("HazardStatusChanges");
            entity.Property(change => change.Status).HasConversion<string>().HasMaxLength(20);

            entity.HasOne<Hazard>()
                .WithMany(hazard => hazard.StatusChanges)
                .HasForeignKey(change => change.HazardId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(change => change.ChangedById)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }

    /// <summary>Private to one person, and gone when their account is deleted.</summary>
    private static void ConfigurePersonal(ModelBuilder builder)
    {
        builder.Entity<SavedPlace>(entity =>
        {
            entity.ToTable("SavedPlaces");
            entity.Property(place => place.Label).HasMaxLength(40);
            entity.Property(place => place.PlaceName).HasMaxLength(200);
            entity.HasIndex(place => new { place.UserId, place.Label }).IsUnique();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(place => place.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SavedTrip>(entity =>
        {
            entity.ToTable("SavedTrips");
            entity.Property(trip => trip.Name).HasMaxLength(100);
            entity.Property(trip => trip.FromName).HasMaxLength(200);
            entity.Property(trip => trip.ToName).HasMaxLength(200);
            entity.Property(trip => trip.Mode).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(trip => new { trip.UserId, trip.Name }).IsUnique();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(trip => trip.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PushDevice>(entity =>
        {
            entity.ToTable("PushDevices");
            entity.Property(device => device.Endpoint).HasMaxLength(1000);
            entity.Property(device => device.P256dh).HasMaxLength(100);
            entity.Property(device => device.Auth).HasMaxLength(40);

            // One device belongs to whoever switched on alerts there last
            entity.HasIndex(device => device.Endpoint).IsUnique();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(device => device.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static IdentityRole CreateRole(string id, string name) => new()
    {
        Id = id,
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        ConcurrencyStamp = id
    };
}
