using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace fove_backend.Data.Migrations
{
    /// <inheritdoc />
    public partial class LetPeopleDeleteTheirAccount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HazardReports_Users_ReporterId",
                table: "HazardReports");

            migrationBuilder.DropForeignKey(
                name: "FK_HazardStatusChanges_Users_ChangedById",
                table: "HazardStatusChanges");

            migrationBuilder.AlterColumn<string>(
                name: "ChangedById",
                table: "HazardStatusChanges",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "ReporterId",
                table: "HazardReports",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddForeignKey(
                name: "FK_HazardReports_Users_ReporterId",
                table: "HazardReports",
                column: "ReporterId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_HazardStatusChanges_Users_ChangedById",
                table: "HazardStatusChanges",
                column: "ChangedById",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HazardReports_Users_ReporterId",
                table: "HazardReports");

            migrationBuilder.DropForeignKey(
                name: "FK_HazardStatusChanges_Users_ChangedById",
                table: "HazardStatusChanges");

            migrationBuilder.AlterColumn<string>(
                name: "ChangedById",
                table: "HazardStatusChanges",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ReporterId",
                table: "HazardReports",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_HazardReports_Users_ReporterId",
                table: "HazardReports",
                column: "ReporterId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_HazardStatusChanges_Users_ChangedById",
                table: "HazardStatusChanges",
                column: "ChangedById",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
