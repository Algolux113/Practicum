using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Practicum.Bookings.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingSeatCommandOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "booking_seat_command_outbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BookingId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    Cancel = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_booking_seat_command_outbox", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_booking_seat_command_outbox_CreatedAt_Id",
                table: "booking_seat_command_outbox",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.Sql("""
                INSERT INTO booking_seat_command_outbox ("Id", "BookingId", "EventId", "Cancel", "CreatedAt")
                SELECT id, id, event_id, FALSE, created_at
                FROM bookings
                WHERE status = 'Pending';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "booking_seat_command_outbox");
        }
    }
}
