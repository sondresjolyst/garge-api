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
