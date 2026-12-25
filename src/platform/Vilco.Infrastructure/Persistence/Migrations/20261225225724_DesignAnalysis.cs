using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vilco.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225225724_DesignAnalysis : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Files accepted before this version have no clean copy. Uploading them again creates one.
        migrationBuilder.Sql("UPDATE DesignAssets SET ProcessingStatus = 'Failed' WHERE ProcessingStatus = 'Ready'");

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

        migrationBuilder.CreateTable(
            name: "DesignAnalysisRuns",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Mode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Provider = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                IdempotencyKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                FailureSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                SharedPatternsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DesignAnalysisRuns", x => x.Id);
                table.ForeignKey(
                    name: "FK_DesignAnalysisRuns_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "DesignAssetVariants",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                StorageKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                MediaType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DesignAssetVariants", x => x.Id);
                table.ForeignKey(
                    name: "FK_DesignAssetVariants_DesignAssets_AssetId",
                    column: x => x.AssetId,
                    principalTable: "DesignAssets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ModelExecutions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ScreenId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Provider = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                PromptVersion = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                Outcome = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                InputTokens = table.Column<int>(type: "int", nullable: false),
                OutputTokens = table.Column<int>(type: "int", nullable: false),
                EstimatedCostUsd = table.Column<decimal>(type: "decimal(12,6)", precision: 12, scale: 6, nullable: false),
                LatencyMs = table.Column<int>(type: "int", nullable: false),
                ProviderRequestId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                CorrelationId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ModelExecutions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DesignAnalysisArtifacts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ScreenId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Kind = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                SchemaVersion = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                StorageKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                Sha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DesignAnalysisArtifacts", x => x.Id);
                table.ForeignKey(
                    name: "FK_DesignAnalysisArtifacts_DesignAnalysisRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "DesignAnalysisRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "DesignScreens",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Purpose = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Width = table.Column<int>(type: "int", nullable: false),
                Height = table.Column<int>(type: "int", nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                FailureSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                WarningsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ReviewStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DesignScreens", x => x.Id);
                table.ForeignKey(
                    name: "FK_DesignScreens_DesignAnalysisRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "DesignAnalysisRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DesignScreens_DesignAssets_AssetId",
                    column: x => x.AssetId,
                    principalTable: "DesignAssets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "DesignTokens",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Category = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Name = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                Value = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                UsageCount = table.Column<int>(type: "int", nullable: false),
                IsEdited = table.Column<bool>(type: "bit", nullable: false),
                ReviewStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DesignTokens", x => x.Id);
                table.ForeignKey(
                    name: "FK_DesignTokens_DesignAnalysisRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "DesignAnalysisRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "DesignElements",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ScreenId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Key = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Type = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                X = table.Column<double>(type: "float", nullable: false),
                Y = table.Column<double>(type: "float", nullable: false),
                Width = table.Column<double>(type: "float", nullable: false),
                Height = table.Column<double>(type: "float", nullable: false),
                OriginEvidence = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Confidence = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                IsEdited = table.Column<bool>(type: "bit", nullable: false),
                ReviewStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DesignElements", x => x.Id);
                table.ForeignKey(
                    name: "FK_DesignElements_DesignScreens_ScreenId",
                    column: x => x.ScreenId,
                    principalTable: "DesignScreens",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ScreenLinks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                FromScreenId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ElementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ToScreenId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                ReviewStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ScreenLinks", x => x.Id);
                table.ForeignKey(
                    name: "FK_ScreenLinks_DesignAnalysisRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "DesignAnalysisRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ScreenLinks_DesignScreens_FromScreenId",
                    column: x => x.FromScreenId,
                    principalTable: "DesignScreens",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ScreenLinks_DesignScreens_ToScreenId",
                    column: x => x.ToScreenId,
                    principalTable: "DesignScreens",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DesignAnalysisArtifacts_RunId",
            table: "DesignAnalysisArtifacts",
            column: "RunId");

        migrationBuilder.CreateIndex(
            name: "IX_DesignAnalysisArtifacts_ScreenId",
            table: "DesignAnalysisArtifacts",
            column: "ScreenId");

        migrationBuilder.CreateIndex(
            name: "IX_DesignAnalysisArtifacts_StorageKey",
            table: "DesignAnalysisArtifacts",
            column: "StorageKey",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DesignAnalysisRuns_ProjectId_CreatedAtUtc",
            table: "DesignAnalysisRuns",
            columns: new[] { "ProjectId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_DesignAnalysisRuns_ProjectId_IdempotencyKey",
            table: "DesignAnalysisRuns",
            columns: new[] { "ProjectId", "IdempotencyKey" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DesignAssetVariants_AssetId_Kind",
            table: "DesignAssetVariants",
            columns: new[] { "AssetId", "Kind" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DesignElements_ScreenId_Key",
            table: "DesignElements",
            columns: new[] { "ScreenId", "Key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DesignScreens_AssetId",
            table: "DesignScreens",
            column: "AssetId");

        migrationBuilder.CreateIndex(
            name: "IX_DesignScreens_RunId_Position",
            table: "DesignScreens",
            columns: new[] { "RunId", "Position" });

        migrationBuilder.CreateIndex(
            name: "IX_DesignTokens_RunId",
            table: "DesignTokens",
            column: "RunId");

        migrationBuilder.CreateIndex(
            name: "IX_ModelExecutions_ProjectId_OccurredAtUtc",
            table: "ModelExecutions",
            columns: new[] { "ProjectId", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_ModelExecutions_RunId",
            table: "ModelExecutions",
            column: "RunId");

        migrationBuilder.CreateIndex(
            name: "IX_ScreenLinks_FromScreenId",
            table: "ScreenLinks",
            column: "FromScreenId");

        migrationBuilder.CreateIndex(
            name: "IX_ScreenLinks_RunId",
            table: "ScreenLinks",
            column: "RunId");

        migrationBuilder.CreateIndex(
            name: "IX_ScreenLinks_ToScreenId",
            table: "ScreenLinks",
            column: "ToScreenId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DesignAnalysisArtifacts");

        migrationBuilder.DropTable(
            name: "DesignAssetVariants");

        migrationBuilder.DropTable(
            name: "DesignElements");

        migrationBuilder.DropTable(
            name: "DesignTokens");

        migrationBuilder.DropTable(
            name: "ModelExecutions");

        migrationBuilder.DropTable(
            name: "ScreenLinks");

        migrationBuilder.DropTable(
            name: "DesignScreens");

        migrationBuilder.DropTable(
            name: "DesignAnalysisRuns");

        migrationBuilder.DropColumn(
            name: "ExternalAiConsentAtUtc",
            table: "Organizations");

        migrationBuilder.DropColumn(
            name: "ExternalAiConsentByUserId",
            table: "Organizations");

        migrationBuilder.DropColumn(
            name: "ExternalAiProvider",
            table: "Organizations");
    }
}
