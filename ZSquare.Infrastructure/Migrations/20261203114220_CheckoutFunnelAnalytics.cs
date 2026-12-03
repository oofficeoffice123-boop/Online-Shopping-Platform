using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZSquare.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CheckoutFunnelAnalytics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AnalyticsEvents",
                columns: table => new
                {
                    AnalyticsEventId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EventName = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false),
                    TransactionId = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsEvents", x => x.AnalyticsEventId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsEvents_EventName_OccurredAt_DeviceType",
                table: "AnalyticsEvents",
                columns: new[] { "EventName", "OccurredAt", "DeviceType" });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsEvents_SessionId_OccurredAt",
                table: "AnalyticsEvents",
                columns: new[] { "SessionId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsEvents_TransactionId",
                table: "AnalyticsEvents",
                column: "TransactionId",
                unique: true,
                filter: "[TransactionId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AnalyticsEvents");
        }
    }
}
