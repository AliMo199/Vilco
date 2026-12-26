using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vilco.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226050228_AiConnections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ExternalAiConsentAtUtc",
            table: "Organizations");

        migrationBuilder.DropColumn(
            name: "ExternalAiConsentByUserId",
            table: "Organizations");

        migrationBuilder.DropColumn(
            name: "ExternalAiProvider",
            table: "Organizations");

        migrationBuilder.AddColumn<Guid>(
            name: "AiRevision",
            table: "DesignAnalysisRuns",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AiConnections",
            columns: table => new
            {
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Revision = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                BaseUrl = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ProtectedKey = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                InputPrice = table.Column<decimal>(type: "decimal(10,4)", precision: 10, scale: 4, nullable: false),
                OutputPrice = table.Column<decimal>(type: "decimal(10,4)", precision: 10, scale: 4, nullable: false),
                ConfiguredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiConnections", x => x.OrganizationId);
                table.ForeignKey(
                    name: "FK_AiConnections_Organizations_OrganizationId",
                    column: x => x.OrganizationId,
                    principalTable: "Organizations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AiConnections");

        migrationBuilder.DropColumn(
            name: "AiRevision",
            table: "DesignAnalysisRuns");

        migrationBuilder.AddColumn<DateTime>(
            name: "ExternalAiConsentAtUtc",
            table: "Organizations",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ExternalAiConsentByUserId",
            table: "Organizations",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ExternalAiProvider",
            table: "Organizations",
            type: "nvarchar(40)",
            maxLength: 40,
            nullable: true);
    }
}
