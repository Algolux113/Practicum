using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Practicum.Events.Infrastructure.Migrations;

public partial class _20261209180001_AddBookingCompletionResult : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("completed", "booking_seat_result_outbox", type: "boolean", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("completed", "booking_seat_result_outbox");
    }
}
