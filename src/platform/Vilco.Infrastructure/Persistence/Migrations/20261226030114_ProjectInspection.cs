using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vilco.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226030114_ProjectInspection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AppliedShiftsJson",
            table: "GenerationJobs",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ProposedShiftsJson",
            table: "GenerationJobs",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "RepairAttempt",
            table: "GenerationJobs",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "RepairOfId",
            table: "GenerationJobs",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RepairOutcome",
            table: "GenerationJobs",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "VisualScore",
            table: "GenerationJobs",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "ChangedPixels",
            table: "GenerationCaptures",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DifferenceKey",
            table: "GenerationCaptures",
            type: "nvarchar(320)",
            maxLength: 320,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ExpectedElements",
            table: "GenerationCaptures",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "FoundElements",
            table: "GenerationCaptures",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<double>(
            name: "Similarity",
            table: "GenerationCaptures",
            type: "float",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "QualityIssues",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CaptureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                ElementName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Message = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_QualityIssues", x => x.Id);
                table.ForeignKey(
                    name: "FK_QualityIssues_GenerationCaptures_CaptureId",
                    column: x => x.CaptureId,
                    principalTable: "GenerationCaptures",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_GenerationJobs_RepairOfId",
            table: "GenerationJobs",
            column: "RepairOfId");

        migrationBuilder.CreateIndex(
            name: "IX_GenerationCaptures_AssetId",
            table: "GenerationCaptures",
            column: "AssetId");

        migrationBuilder.CreateIndex(
            name: "IX_QualityIssues_CaptureId_Position",
            table: "QualityIssues",
            columns: new[] { "CaptureId", "Position" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_GenerationJobs_GenerationJobs_RepairOfId",
            table: "GenerationJobs",
            column: "RepairOfId",
            principalTable: "GenerationJobs",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_GenerationJobs_GenerationJobs_RepairOfId",
            table: "GenerationJobs");

        migrationBuilder.DropTable(
            name: "QualityIssues");

        migrationBuilder.DropIndex(
            name: "IX_GenerationJobs_RepairOfId",
            table: "GenerationJobs");

        migrationBuilder.DropIndex(
            name: "IX_GenerationCaptures_AssetId",
            table: "GenerationCaptures");

        migrationBuilder.DropColumn(
            name: "AppliedShiftsJson",
            table: "GenerationJobs");

        migrationBuilder.DropColumn(
            name: "ProposedShiftsJson",
            table: "GenerationJobs");

        migrationBuilder.DropColumn(
            name: "RepairAttempt",
            table: "GenerationJobs");

        migrationBuilder.DropColumn(
            name: "RepairOfId",
            table: "GenerationJobs");

        migrationBuilder.DropColumn(
            name: "RepairOutcome",
            table: "GenerationJobs");

        migrationBuilder.DropColumn(
            name: "VisualScore",
            table: "GenerationJobs");

        migrationBuilder.DropColumn(
            name: "ChangedPixels",
            table: "GenerationCaptures");

        migrationBuilder.DropColumn(
            name: "DifferenceKey",
            table: "GenerationCaptures");

        migrationBuilder.DropColumn(
            name: "ExpectedElements",
            table: "GenerationCaptures");

        migrationBuilder.DropColumn(
            name: "FoundElements",
            table: "GenerationCaptures");

        migrationBuilder.DropColumn(
            name: "Similarity",
            table: "GenerationCaptures");
    }
}
