using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace garge_api.Migrations;

/// <inheritdoc />
public partial class AddConsentLogAndMarketingIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CookieBannerEnabled",
            table: "AppSettings");

        migrationBuilder.AddColumn<string>(
            name: "GoogleAnalyticsId",
            table: "AppSettings",
            type: "character varying(22)",
            maxLength: 22,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MetaPixelId",
            table: "AppSettings",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TikTokPixelId",
            table: "AppSettings",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ConsentRecords",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ConsentId = table.Column<Guid>(type: "uuid", nullable: false),
                Marketing = table.Column<bool>(type: "boolean", nullable: false),
                NoticeVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                SchemaVersion = table.Column<int>(type: "integer", nullable: false),
                DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                Source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ConsentRecords", x => x.Id);
            });

        migrationBuilder.UpdateData(
            table: "AppSettings",
            keyColumn: "Id",
            keyValue: 1,
            columns: new[] { "GoogleAnalyticsId", "MetaPixelId", "TikTokPixelId" },
            values: new object[] { null, null, null });

        migrationBuilder.CreateIndex(
            name: "IX_ConsentRecords_ConsentId_DecidedAt",
            table: "ConsentRecords",
            columns: new[] { "ConsentId", "DecidedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ConsentRecords_DecidedAt",
            table: "ConsentRecords",
            column: "DecidedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ConsentRecords");

        migrationBuilder.DropColumn(
            name: "GoogleAnalyticsId",
            table: "AppSettings");

        migrationBuilder.DropColumn(
            name: "MetaPixelId",
            table: "AppSettings");

        migrationBuilder.DropColumn(
            name: "TikTokPixelId",
            table: "AppSettings");

        migrationBuilder.AddColumn<bool>(
            name: "CookieBannerEnabled",
            table: "AppSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.UpdateData(
            table: "AppSettings",
            keyColumn: "Id",
            keyValue: 1,
            column: "CookieBannerEnabled",
            value: true);
    }
}
