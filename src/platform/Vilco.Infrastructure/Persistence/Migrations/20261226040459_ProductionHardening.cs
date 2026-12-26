using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vilco.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226040459_ProductionHardening : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "DeletedAtUtc",
            table: "Projects",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "PurgedAtUtc",
            table: "Projects",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "DeletedAtUtc",
            table: "Organizations",
            type: "datetime2",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "UsageRecords",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Operation = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Quantity = table.Column<long>(type: "bigint", nullable: false),
                EstimatedCostUsd = table.Column<decimal>(type: "decimal(12,6)", precision: 12, scale: 6, nullable: false),
                OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UsageRecords", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Projects_DeletedAtUtc",
            table: "Projects",
            column: "DeletedAtUtc",
            filter: "[DeletedAtUtc] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_PlatformJobs_CompletedAtUtc",
            table: "PlatformJobs",
            column: "CompletedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_DispatchedAtUtc",
            table: "OutboxMessages",
            column: "DispatchedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_AuditEvents_OccurredAtUtc",
            table: "AuditEvents",
            column: "OccurredAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_UsageRecords_OrganizationId_OccurredAtUtc",
            table: "UsageRecords",
            columns: new[] { "OrganizationId", "OccurredAtUtc" });

        // Approved versions still cannot change. They can only go together with a project that someone deleted.
        migrationBuilder.Sql(
            """
            ALTER TRIGGER TR_BlueprintVersions_Immutable ON BlueprintVersions AFTER UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (
                    SELECT 1 FROM deleted AS version
                    WHERE version.Status = 'Approved'
                      AND (EXISTS (SELECT 1 FROM inserted)
                           OR NOT EXISTS (
                               SELECT 1 FROM Blueprints AS blueprint
                               JOIN Projects AS project ON project.Id = blueprint.ProjectId
                               WHERE blueprint.Id = version.BlueprintId AND project.DeletedAtUtc IS NOT NULL)))
                    THROW 51000, 'Approved Blueprint versions cannot be changed.', 1;
            END
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TRIGGER TR_BlueprintVersions_Immutable ON BlueprintVersions AFTER UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted WHERE Status = 'Approved')
                    THROW 51000, 'Approved Blueprint versions cannot be changed.', 1;
            END
            """);

        migrationBuilder.DropTable(
            name: "UsageRecords");

        migrationBuilder.DropIndex(
            name: "IX_Projects_DeletedAtUtc",
            table: "Projects");

        migrationBuilder.DropIndex(
            name: "IX_PlatformJobs_CompletedAtUtc",
            table: "PlatformJobs");

        migrationBuilder.DropIndex(
            name: "IX_OutboxMessages_DispatchedAtUtc",
            table: "OutboxMessages");

        migrationBuilder.DropIndex(
            name: "IX_AuditEvents_OccurredAtUtc",
            table: "AuditEvents");

        migrationBuilder.DropColumn(
            name: "DeletedAtUtc",
            table: "Projects");

        migrationBuilder.DropColumn(
            name: "PurgedAtUtc",
            table: "Projects");

        migrationBuilder.DropColumn(
            name: "DeletedAtUtc",
            table: "Organizations");
    }
}
