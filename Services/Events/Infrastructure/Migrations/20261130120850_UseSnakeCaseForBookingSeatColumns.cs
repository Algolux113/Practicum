using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Practicum.Events.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130120850_UseSnakeCaseForBookingSeatColumns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(
            name: "Reserved",
            table: "booking_seat_result_outbox",
            newName: "reserved");

        migrationBuilder.RenameColumn(
            name: "EventId",
            table: "booking_seat_result_outbox",
            newName: "event_id");

        migrationBuilder.RenameColumn(
            name: "BookingId",
            table: "booking_seat_result_outbox",
            newName: "booking_id");

        migrationBuilder.RenameColumn(
            name: "Cancelled",
            table: "booking_seat_reservations",
            newName: "cancelled");

        migrationBuilder.RenameColumn(
            name: "ReservedSeats",
            table: "booking_seat_reservations",
            newName: "reserved_seats");

        migrationBuilder.RenameColumn(
            name: "EventId",
            table: "booking_seat_reservations",
            newName: "event_id");

        migrationBuilder.RenameColumn(
            name: "BookingId",
            table: "booking_seat_reservations",
            newName: "booking_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(
            name: "reserved",
            table: "booking_seat_result_outbox",
            newName: "Reserved");

        migrationBuilder.RenameColumn(
            name: "event_id",
            table: "booking_seat_result_outbox",
            newName: "EventId");

        migrationBuilder.RenameColumn(
            name: "booking_id",
            table: "booking_seat_result_outbox",
            newName: "BookingId");

        migrationBuilder.RenameColumn(
            name: "cancelled",
            table: "booking_seat_reservations",
            newName: "Cancelled");

        migrationBuilder.RenameColumn(
            name: "reserved_seats",
            table: "booking_seat_reservations",
            newName: "ReservedSeats");

        migrationBuilder.RenameColumn(
            name: "event_id",
            table: "booking_seat_reservations",
            newName: "EventId");

        migrationBuilder.RenameColumn(
            name: "booking_id",
            table: "booking_seat_reservations",
            newName: "BookingId");
    }
}
