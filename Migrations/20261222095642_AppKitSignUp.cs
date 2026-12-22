using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace garge_api.Migrations;

/// <summary>
/// Adds the AppKit.Auth sign-up tables, makes the email index unique and adds the removal reminder column. Each
/// accepted terms record on a user moves to AccountConsents as a terms row and an age row with the source
/// migration, and the three terms columns are dropped. Down copies the latest terms row of each user back.
/// </summary>
public partial class AppKitSignUp : Migration
{
    /// <summary>A terms row and an age row for each user who accepted the terms. A deleted user keeps no locale.</summary>
    private const string CopyTermsSql = """
        INSERT INTO "AccountConsents" ("UserId", "Document", "Version", "Locale", "AcceptedAt", "Source", "Ip")
        SELECT u."Id", d."Document", CASE WHEN d."Document" = 'age' THEN '16' ELSE COALESCE(u."TermsVersion", 'unversioned') END,
               CASE WHEN u."IsDeleted" THEN NULL ELSE 'en' END, u."TermsAcceptedAt", 'migration',
               CASE WHEN u."IsDeleted" THEN NULL ELSE u."TermsAcceptedIp" END
        FROM "AspNetUsers" u
        CROSS JOIN (VALUES ('terms'), ('age')) AS d ("Document")
        WHERE u."TermsAcceptedAt" IS NOT NULL
        ORDER BY u."TermsAcceptedAt", u."Id", d."Document" DESC;
        """;

    /// <summary>Stops the migration with a clear message when two accounts share one email.</summary>
    private const string NoDuplicateEmailsSql = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM "AspNetUsers" WHERE "NormalizedEmail" IS NOT NULL GROUP BY "NormalizedEmail" HAVING count(*) > 1) THEN
                RAISE EXCEPTION 'AppKitSignUp needs one account per email. Merge or remove the accounts that share a NormalizedEmail, then run the migration again.';
            END IF;
        END $$;
        """;

    /// <summary>The latest terms row of each user back on the user.</summary>
    private const string CopyTermsBackSql = """
        UPDATE "AspNetUsers" u
        SET "TermsAcceptedAt" = c."AcceptedAt", "TermsVersion" = NULLIF(LEFT(c."Version", 40), 'unversioned'), "TermsAcceptedIp" = c."Ip"
        FROM (
            SELECT DISTINCT ON ("UserId") "UserId", "AcceptedAt", "Version", "Ip"
            FROM "AccountConsents"
            WHERE "Document" = 'terms'
            ORDER BY "UserId", "AcceptedAt" DESC, "Id" DESC
        ) c
        WHERE u."Id" = c."UserId";
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AccountConsents",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                UserId = table.Column<string>(type: "text", nullable: false),
                Document = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Locale = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                AcceptedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccountConsents", x => x.Id);
                table.ForeignKey(
                    name: "FK_AccountConsents_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ConsentRequirements",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Document = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                MarkedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                EffectiveFrom = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ConsentRequirements", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SignUpMailLogs",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                AddressHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                MailboxHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Day = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Count = table.Column<int>(type: "integer", nullable: false),
                LastSentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SignUpMailLogs", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AccountConsents_UserId_Document_AcceptedAt",
            table: "AccountConsents",
            columns: new[] { "UserId", "Document", "AcceptedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ConsentRequirements_Document_EffectiveFrom",
            table: "ConsentRequirements",
            columns: new[] { "Document", "EffectiveFrom" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SignUpMailLogs_AddressHash_Kind_Day",
            table: "SignUpMailLogs",
            columns: new[] { "AddressHash", "Kind", "Day" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SignUpMailLogs_Day",
            table: "SignUpMailLogs",
            column: "Day");

        migrationBuilder.CreateIndex(
            name: "IX_SignUpMailLogs_MailboxHash_Day",
            table: "SignUpMailLogs",
            columns: new[] { "MailboxHash", "Day" });

        migrationBuilder.AddColumn<DateTime>(
            name: "RemovalReminderSentAt",
            table: "AspNetUsers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.Sql(CopyTermsSql);

        migrationBuilder.Sql(NoDuplicateEmailsSql);

        migrationBuilder.DropIndex(
            name: "EmailIndex",
            table: "AspNetUsers");

        migrationBuilder.CreateIndex(
            name: "EmailIndex",
            table: "AspNetUsers",
            column: "NormalizedEmail",
            unique: true);

        migrationBuilder.DropColumn(
            name: "TermsAcceptedAt",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "TermsAcceptedIp",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "TermsVersion",
            table: "AspNetUsers");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "TermsAcceptedAt",
            table: "AspNetUsers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TermsAcceptedIp",
            table: "AspNetUsers",
            type: "character varying(45)",
            maxLength: 45,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TermsVersion",
            table: "AspNetUsers",
            type: "character varying(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.Sql(CopyTermsBackSql);

        migrationBuilder.DropTable(
            name: "AccountConsents");

        migrationBuilder.DropTable(
            name: "ConsentRequirements");

        migrationBuilder.DropTable(
            name: "SignUpMailLogs");

        migrationBuilder.DropColumn(
            name: "RemovalReminderSentAt",
            table: "AspNetUsers");

        migrationBuilder.DropIndex(
            name: "EmailIndex",
            table: "AspNetUsers");

        migrationBuilder.CreateIndex(
            name: "EmailIndex",
            table: "AspNetUsers",
            column: "NormalizedEmail");
    }
}
