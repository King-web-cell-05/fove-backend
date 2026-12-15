
using fove_backend.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<EmailVerificationCode> EmailVerificationCodes =>
        Set<EmailVerificationCode>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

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
    }

    private static IdentityRole CreateRole(string id, string name) => new()
    {
        Id = id,
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        ConcurrencyStamp = id
    };
}
