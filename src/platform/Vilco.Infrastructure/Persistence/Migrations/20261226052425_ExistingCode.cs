using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vilco.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226052425_ExistingCode : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Kind",
            table: "Projects",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Design");

        migrationBuilder.AlterColumn<Guid>(
            name: "ScreenId",
            table: "ModelExecutions",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AddColumn<int>(
            name: "ContextTokens",
            table: "AiConnections",
            type: "int",
            nullable: false,
            defaultValue: 16000);

        migrationBuilder.CreateTable(
            name: "CodeVersions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                FileName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ArchiveKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                ArchiveSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                ArchiveSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                FailureSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                OverviewJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                ChecksJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                ChangeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CodeVersions", x => x.Id);
                table.ForeignKey(
                    name: "FK_CodeVersions_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CodeChanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BaseVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Request = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                MayChangeTests = table.Column<bool>(type: "bit", nullable: false),
                IdempotencyKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                AiRevision = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Stage = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Attempt = table.Column<int>(type: "int", nullable: false),
                Summary = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                ResultKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                PatchKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                ChecksJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                MadeChecksWorse = table.Column<bool>(type: "bit", nullable: true),
                FailureSummary = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CodeChanges", x => x.Id);
                table.ForeignKey(
                    name: "FK_CodeChanges_CodeVersions_BaseVersionId",
                    column: x => x.BaseVersionId,
                    principalTable: "CodeVersions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CodeChanges_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CodeChanges_BaseVersionId",
            table: "CodeChanges",
            column: "BaseVersionId");

        migrationBuilder.CreateIndex(
            name: "IX_CodeChanges_ProjectId_CreatedAtUtc",
            table: "CodeChanges",
            columns: new[] { "ProjectId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_CodeChanges_ProjectId_IdempotencyKey",
            table: "CodeChanges",
            columns: new[] { "ProjectId", "IdempotencyKey" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CodeVersions_ProjectId_Number",
            table: "CodeVersions",
            columns: new[] { "ProjectId", "Number" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CodeChanges");

        migrationBuilder.DropTable(
            name: "CodeVersions");

        migrationBuilder.DropColumn(
            name: "Kind",
            table: "Projects");

        migrationBuilder.DropColumn(
            name: "ContextTokens",
            table: "AiConnections");

        migrationBuilder.AlterColumn<Guid>(
            name: "ScreenId",
            table: "ModelExecutions",
            type: "uniqueidentifier",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);
    }
}
