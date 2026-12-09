using Microsoft.EntityFrameworkCore;
using Practicum.Events.Domain.Models;

namespace Practicum.Events.Infrastructure.DataAccess;

public class EventsDbContext(DbContextOptions<EventsDbContext> options) : DbContext(options)
{
    public DbSet<Event> Events => Set<Event>();
    internal DbSet<ProcessedBookingConfirmation> ProcessedBookingConfirmations => Set<ProcessedBookingConfirmation>();
    internal DbSet<BookingSeatReservation> BookingSeatReservations => Set<BookingSeatReservation>();
    internal DbSet<PendingSeatResult> PendingSeatResults => Set<PendingSeatResult>();

    internal const string BookingConfirmationKey = "pk_processed_booking_confirmations";
    internal const string BookingSeatKey = "pk_booking_seat_reservations";
    internal const string BookingSeatResultKey = "pk_booking_seat_result_outbox";

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        UpdateVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        UpdateVersions();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void UpdateVersions()
    {
        foreach (var entry in ChangeTracker.Entries()
                     .Where(entry => entry.Entity is Event &&
                                     entry.State is EntityState.Added or EntityState.Modified))
        {
            entry.Property("Version").CurrentValue = Guid.NewGuid();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(EventsDbContext).Assembly);
        modelBuilder.Entity<ProcessedBookingConfirmation>(builder =>
        {
            builder.ToTable("processed_booking_confirmations");
            builder.HasKey(item => item.BookingId).HasName(BookingConfirmationKey);
            builder.Property(item => item.BookingId).HasColumnName("booking_id").ValueGeneratedNever();
        });
        modelBuilder.Entity<BookingSeatReservation>(builder =>
        {
            builder.ToTable("booking_seat_reservations");
            builder.HasKey(item => item.BookingId).HasName(BookingSeatKey);
            builder.Property(item => item.BookingId).HasColumnName("booking_id");
            builder.Property(item => item.EventId).HasColumnName("event_id");
            builder.Property(item => item.ReservedSeats).HasColumnName("reserved_seats");
            builder.Property(item => item.Cancelled).HasColumnName("cancelled").IsConcurrencyToken();
        });
        modelBuilder.Entity<PendingSeatResult>(builder =>
        {
            builder.ToTable("booking_seat_result_outbox");
            builder.HasKey(item => item.BookingId).HasName(BookingSeatResultKey);
            builder.Property(item => item.BookingId).HasColumnName("booking_id");
            builder.Property(item => item.EventId).HasColumnName("event_id");
            builder.Property(item => item.Reserved).HasColumnName("reserved");
            builder.Property(item => item.Completed).HasColumnName("completed").HasDefaultValue(false);
        });
    }
}
