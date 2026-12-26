using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vilco.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226002025_Generation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "StyleJson",
            table: "DesignElements",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "GenerationJobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BlueprintVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                IdempotencyKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Stage = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                AdapterId = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                AdapterVersion = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                FileCount = table.Column<int>(type: "int", nullable: false),
                SourceKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                ArchiveKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                ArchiveSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                ArchiveSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                FailureSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GenerationJobs", x => x.Id);
                table.ForeignKey(
                    name: "FK_GenerationJobs_BlueprintVersions_BlueprintVersionId",
                    column: x => x.BlueprintVersionId,
                    principalTable: "BlueprintVersions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_GenerationJobs_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "GenerationCaptures",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GenerationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                ScreenName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                StorageKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                Width = table.Column<int>(type: "int", nullable: false),
                Height = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GenerationCaptures", x => x.Id);
                table.ForeignKey(
                    name: "FK_GenerationCaptures_GenerationJobs_GenerationId",
                    column: x => x.GenerationId,
                    principalTable: "GenerationJobs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "GenerationChecks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GenerationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                DurationMs = table.Column<int>(type: "int", nullable: false),
                Log = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GenerationChecks", x => x.Id);
                table.ForeignKey(
                    name: "FK_GenerationChecks_GenerationJobs_GenerationId",
                    column: x => x.GenerationId,
                    principalTable: "GenerationJobs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_GenerationCaptures_GenerationId_Position",
            table: "GenerationCaptures",
            columns: new[] { "GenerationId", "Position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_GenerationChecks_GenerationId_Name",
            table: "GenerationChecks",
            columns: new[] { "GenerationId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_GenerationJobs_BlueprintVersionId",
            table: "GenerationJobs",
            column: "BlueprintVersionId");

        migrationBuilder.CreateIndex(
            name: "IX_GenerationJobs_ProjectId_CreatedAtUtc",
            table: "GenerationJobs",
            columns: new[] { "ProjectId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_GenerationJobs_ProjectId_IdempotencyKey",
            table: "GenerationJobs",
            columns: new[] { "ProjectId", "IdempotencyKey" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "GenerationCaptures");

        migrationBuilder.DropTable(
            name: "GenerationChecks");

        migrationBuilder.DropTable(
            name: "GenerationJobs");

        migrationBuilder.DropColumn(
            name: "StyleJson",
            table: "DesignElements");
    }
}
