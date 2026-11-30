using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Practicum.Bookings.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130120848_UseSnakeCaseForBookingSeatCommandColumns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(
            name: "Cancel",
            table: "booking_seat_command_outbox",
            newName: "cancel");

        migrationBuilder.RenameColumn(
            name: "Id",
            table: "booking_seat_command_outbox",
            newName: "id");

        migrationBuilder.RenameColumn(
            name: "EventId",
            table: "booking_seat_command_outbox",
            newName: "event_id");

        migrationBuilder.RenameColumn(
            name: "CreatedAt",
            table: "booking_seat_command_outbox",
            newName: "created_at");

        migrationBuilder.RenameColumn(
            name: "BookingId",
            table: "booking_seat_command_outbox",
            newName: "booking_id");

        migrationBuilder.RenameIndex(
            name: "IX_booking_seat_command_outbox_CreatedAt_Id",
            table: "booking_seat_command_outbox",
            newName: "IX_booking_seat_command_outbox_created_at_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(
            name: "cancel",
            table: "booking_seat_command_outbox",
            newName: "Cancel");

        migrationBuilder.RenameColumn(
            name: "id",
            table: "booking_seat_command_outbox",
            newName: "Id");

        migrationBuilder.RenameColumn(
            name: "event_id",
            table: "booking_seat_command_outbox",
            newName: "EventId");

        migrationBuilder.RenameColumn(
            name: "created_at",
            table: "booking_seat_command_outbox",
            newName: "CreatedAt");

        migrationBuilder.RenameColumn(
            name: "booking_id",
            table: "booking_seat_command_outbox",
            newName: "BookingId");

        migrationBuilder.RenameIndex(
            name: "IX_booking_seat_command_outbox_created_at_id",
            table: "booking_seat_command_outbox",
            newName: "IX_booking_seat_command_outbox_CreatedAt_Id");
    }
}
