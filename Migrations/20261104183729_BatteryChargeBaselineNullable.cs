using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations
{
    /// <inheritdoc />
    public partial class BatteryChargeBaselineNullable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<float>(
                name: "RestingAtTime",
                table: "BatteryChargeEvents",
                type: "real",
                nullable: true,
                oldClrType: typeof(float),
                oldType: "real");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Fill the nulls here instead of through defaultValue, which would leave DEFAULT 0 on the column.
            migrationBuilder.Sql("""UPDATE "BatteryChargeEvents" SET "RestingAtTime" = 0 WHERE "RestingAtTime" IS NULL;""");

            migrationBuilder.AlterColumn<float>(
                name: "RestingAtTime",
                table: "BatteryChargeEvents",
                type: "real",
                nullable: false,
                oldClrType: typeof(float),
                oldType: "real",
                oldNullable: true);
        }
    }
}
