using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mso.Api.Migrations
{
    /// <inheritdoc />
    public partial class BillingSubscriptionLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BillingCheckoutUrl",
                table: "Tenants",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BillingPendingPlan",
                table: "Tenants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillingRequestId",
                table: "Tenants",
                type: "text",
                nullable: true);

            migrationBuilder.Sql(
                "UPDATE \"Tenants\" SET \"Plan\" = 0, \"BillingStatus\" = 0, " +
                "\"BillingProviderReference\" = NULL " +
                "WHERE \"BillingStatus\" = 1 AND \"BillingPendingPlan\" IS NULL;");

            migrationBuilder.CreateTable(
                name: "BillingWebhookEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<string>(type: "text", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    ResourceId = table.Column<string>(type: "text", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingWebhookEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillingWebhookEvents_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingWebhookEvents_EventId",
                table: "BillingWebhookEvents",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingWebhookEvents_TenantId",
                table: "BillingWebhookEvents",
                column: "TenantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillingWebhookEvents");

            migrationBuilder.DropColumn(
                name: "BillingCheckoutUrl",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BillingPendingPlan",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BillingRequestId",
                table: "Tenants");
        }
    }
}
