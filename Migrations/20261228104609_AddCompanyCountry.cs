using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations;

/// <inheritdoc />
public partial class AddCompanyCountry : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AddressCountry",
            table: "AppSettings",
            type: "character varying(100)",
            maxLength: 100,
            nullable: false,
            defaultValue: "");

        migrationBuilder.UpdateData(
            table: "AppSettings",
            keyColumn: "Id",
            keyValue: 1,
            column: "AddressCountry",
            value: "");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AddressCountry",
            table: "AppSettings");
    }
}
