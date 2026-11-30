using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Practicum.Bookings.Infrastructure.DataAccess.Configurations;

internal sealed class PendingBookingConfirmationConfiguration : IEntityTypeConfiguration<PendingBookingConfirmation>
{
    public void Configure(EntityTypeBuilder<PendingBookingConfirmation> builder)
    {
        builder.ToTable("booking_confirmation_outbox");
        builder.HasKey(message => message.BookingId);
        builder.Property(message => message.BookingId).HasColumnName("booking_id").ValueGeneratedNever();
        builder.Property(message => message.EventId).HasColumnName("event_id");
        builder.Property(message => message.UserId).HasColumnName("user_id");
        builder.Property(message => message.SeatCount).HasColumnName("seat_count");
        builder.Property(message => message.ConfirmedAt).HasColumnName("confirmed_at");
        builder.HasIndex(message => new { message.ConfirmedAt, message.BookingId });
    }
}
