using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mso.Api.Migrations
{
    /// <inheritdoc />
    public partial class ConfirmExistingUsers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE "Users"
                SET "EmailConfirmed" = TRUE
                WHERE "EmailConfirmed" = FALSE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Existing and newly migrated accounts cannot be distinguished safely.
        }
    }
}
