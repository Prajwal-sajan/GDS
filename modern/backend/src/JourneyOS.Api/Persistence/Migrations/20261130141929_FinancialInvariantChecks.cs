using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JourneyOS.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FinancialInvariantChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_refund_slabs_pct",
                table: "refund_slabs",
                sql: "refund_percent BETWEEN 0 AND 100 AND hours_before >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_payments_amount",
                table: "payments",
                sql: "amount >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_cancellations_amounts",
                table: "cancellations",
                sql: "charge >= 0 AND refund >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_booking_passengers_refund",
                table: "booking_passengers",
                sql: "fare >= 0 AND cancellation_charge >= 0 AND refund_amount >= 0 AND cancellation_charge + refund_amount <= fare");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_refund_slabs_pct",
                table: "refund_slabs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payments_amount",
                table: "payments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_cancellations_amounts",
                table: "cancellations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_booking_passengers_refund",
                table: "booking_passengers");
        }
    }
}
