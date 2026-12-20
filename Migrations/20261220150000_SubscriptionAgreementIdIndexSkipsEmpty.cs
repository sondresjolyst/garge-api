using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionAgreementIdIndexSkipsEmpty : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Subscriptions_VippsAgreementId",
                table: "Subscriptions");

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_VippsAgreementId",
                table: "Subscriptions",
                column: "VippsAgreementId",
                unique: true,
                filter: "\"VippsAgreementId\" <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The unique index without a filter allows one empty agreement id. With more, going back fails here
            // before anything changes, and those subscriptions need resolving first.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF (SELECT count(*) FROM "Subscriptions" WHERE "VippsAgreementId" = '') > 1 THEN
                        RAISE EXCEPTION 'Several subscriptions have no Vipps agreement id, so the unique index without a filter cannot be made. Resolve them first.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Subscriptions_VippsAgreementId",
                table: "Subscriptions");

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_VippsAgreementId",
                table: "Subscriptions",
                column: "VippsAgreementId",
                unique: true);
        }
    }
}
