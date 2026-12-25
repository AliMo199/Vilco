using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vilco.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225234036_RequirementsAndBlueprints : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Blueprints",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LastVersionNumber = table.Column<int>(type: "int", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Blueprints", x => x.Id);
                table.ForeignKey(
                    name: "FK_Blueprints_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "RequirementQuestions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Key = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                Position = table.Column<int>(type: "int", nullable: false),
                Subject = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                Prompt = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                OptionsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                SubjectIdsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                IsCurrent = table.Column<bool>(type: "bit", nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                AnswerValue = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                AnswerText = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                AnsweredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                AnsweredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RequirementQuestions", x => x.Id);
                table.ForeignKey(
                    name: "FK_RequirementQuestions_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BlueprintVersions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BlueprintId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                VersionNumber = table.Column<int>(type: "int", nullable: false),
                SchemaVersion = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                StorageKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                ContentHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ApprovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ApprovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BlueprintVersions", x => x.Id);
                table.ForeignKey(
                    name: "FK_BlueprintVersions_Blueprints_BlueprintId",
                    column: x => x.BlueprintId,
                    principalTable: "Blueprints",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Requirements",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                QuestionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Number = table.Column<int>(type: "int", nullable: false),
                Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Priority = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                EvidenceStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                ReviewStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Requirements", x => x.Id);
                table.ForeignKey(
                    name: "FK_Requirements_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Requirements_RequirementQuestions_QuestionId",
                    column: x => x.QuestionId,
                    principalTable: "RequirementQuestions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "RequirementDecisions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RequirementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Priority = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                ReviewStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                DecidedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RequirementDecisions", x => x.Id);
                table.ForeignKey(
                    name: "FK_RequirementDecisions_Requirements_RequirementId",
                    column: x => x.RequirementId,
                    principalTable: "Requirements",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Blueprints_ProjectId",
            table: "Blueprints",
            column: "ProjectId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BlueprintVersions_BlueprintId_VersionNumber",
            table: "BlueprintVersions",
            columns: new[] { "BlueprintId", "VersionNumber" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_RequirementDecisions_RequirementId_DecidedAtUtc",
            table: "RequirementDecisions",
            columns: new[] { "RequirementId", "DecidedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_RequirementQuestions_ProjectId_Key",
            table: "RequirementQuestions",
            columns: new[] { "ProjectId", "Key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Requirements_ProjectId_Number",
            table: "Requirements",
            columns: new[] { "ProjectId", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Requirements_QuestionId",
            table: "Requirements",
            column: "QuestionId",
            unique: true,
            filter: "[QuestionId] IS NOT NULL");

        // Even a direct SQL statement cannot change or remove an approved version.
        migrationBuilder.Sql(
            """
            CREATE TRIGGER TR_BlueprintVersions_Immutable ON BlueprintVersions AFTER UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted WHERE Status = 'Approved')
                    THROW 51000, 'Approved Blueprint versions cannot be changed.', 1;
            END
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BlueprintVersions");

        migrationBuilder.DropTable(
            name: "RequirementDecisions");

        migrationBuilder.DropTable(
            name: "Blueprints");

        migrationBuilder.DropTable(
            name: "Requirements");

        migrationBuilder.DropTable(
            name: "RequirementQuestions");
    }
}
