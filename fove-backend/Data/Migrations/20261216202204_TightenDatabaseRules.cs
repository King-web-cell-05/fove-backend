using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace fove_backend.Data.Migrations
{
    /// <inheritdoc />
    public partial class TightenDatabaseRules : Migration
    {
        // Hosts such as Supabase can open tables to the internet through their own web
        // API. With row level security and no rules, that way in shows nothing. Our API
        // connects as the owner of the tables, so it is not affected.
        // Add every new table here too, in the migration that creates it.
        private static readonly string[] Tables =
        [
            "Users", "Roles", "UserRoles", "UserClaims", "UserLogins", "UserTokens", "RoleClaims",
            "EmailVerificationCodes", "HazardCategories", "Hazards", "HazardReports",
            "ReportPhotos", "HazardConfirmations", "HazardStatusChanges", "__EFMigrationsHistory"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_HazardReports_HazardId",
                table: "HazardReports");

            migrationBuilder.CreateIndex(
                name: "IX_HazardReports_HazardId_ReporterId",
                table: "HazardReports",
                columns: new[] { "HazardId", "ReporterId" },
                unique: true);

            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"ALTER TABLE \"{table}\" ENABLE ROW LEVEL SECURITY;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"ALTER TABLE \"{table}\" DISABLE ROW LEVEL SECURITY;");
            }

            migrationBuilder.DropIndex(
                name: "IX_HazardReports_HazardId_ReporterId",
                table: "HazardReports");

            migrationBuilder.CreateIndex(
                name: "IX_HazardReports_HazardId",
                table: "HazardReports",
                column: "HazardId");
        }
    }
}
