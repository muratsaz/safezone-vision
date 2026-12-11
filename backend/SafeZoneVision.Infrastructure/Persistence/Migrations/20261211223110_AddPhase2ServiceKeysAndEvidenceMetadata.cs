using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafeZoneVision.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPhase2ServiceKeysAndEvidenceMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EvidenceContentType",
                table: "ViolationEvents",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EvidenceSha256",
                table: "ViolationEvents",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "EvidenceSizeBytes",
                table: "ViolationEvents",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReplacedByTokenHash",
                table: "RefreshTokens",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ServiceApiKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    KeyPrefix = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    KeyHash = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastUsedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceApiKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ServiceApiKeyCameras",
                columns: table => new
                {
                    ServiceApiKeyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CameraId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceApiKeyCameras", x => new { x.ServiceApiKeyId, x.CameraId });
                    table.ForeignKey(
                        name: "FK_ServiceApiKeyCameras_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ServiceApiKeyCameras_ServiceApiKeys_ServiceApiKeyId",
                        column: x => x.ServiceApiKeyId,
                        principalTable: "ServiceApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServiceApiKeyCameras_CameraId",
                table: "ServiceApiKeyCameras",
                column: "CameraId");

            migrationBuilder.CreateIndex(
                name: "UX_ServiceApiKeys_KeyHash",
                table: "ServiceApiKeys",
                column: "KeyHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServiceApiKeyCameras");

            migrationBuilder.DropTable(
                name: "ServiceApiKeys");

            migrationBuilder.DropColumn(
                name: "EvidenceContentType",
                table: "ViolationEvents");

            migrationBuilder.DropColumn(
                name: "EvidenceSha256",
                table: "ViolationEvents");

            migrationBuilder.DropColumn(
                name: "EvidenceSizeBytes",
                table: "ViolationEvents");

            migrationBuilder.DropColumn(
                name: "ReplacedByTokenHash",
                table: "RefreshTokens");
        }
    }
}
