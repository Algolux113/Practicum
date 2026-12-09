using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Practicum.Bookings.Infrastructure.Migrations;

public partial class _20261209180000_AddBookingReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("idempotency_key", "bookings", type: "character varying(128)", maxLength: 128, nullable: true);
        migrationBuilder.AddColumn<DateTime>("next_check_at", "bookings", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<bool>("check_completion", "booking_seat_command_outbox", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.CreateIndex("IX_bookings_status_next_check_at", "bookings", new[] { "status", "next_check_at" });
        migrationBuilder.CreateIndex("IX_bookings_user_id_idempotency_key", "bookings", new[] { "user_id", "idempotency_key" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_bookings_user_id_idempotency_key", "bookings");
        migrationBuilder.DropIndex("IX_bookings_status_next_check_at", "bookings");
        migrationBuilder.DropColumn("idempotency_key", "bookings");
        migrationBuilder.DropColumn("next_check_at", "bookings");
        migrationBuilder.DropColumn("check_completion", "booking_seat_command_outbox");
    }
}
