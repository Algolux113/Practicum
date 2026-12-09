using Microsoft.EntityFrameworkCore;
using Practicum.Bookings.Domain.Models;

namespace Practicum.Bookings.Infrastructure.DataAccess;

public class BookingsDbContext(DbContextOptions<BookingsDbContext> options) : DbContext(options)
{
    public DbSet<Booking> Bookings => Set<Booking>();
    internal DbSet<PendingBookingConfirmation> PendingConfirmations => Set<PendingBookingConfirmation>();
    internal DbSet<PendingSeatCommand> PendingSeatCommands => Set<PendingSeatCommand>();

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
                     .Where(entry => entry.Entity is Booking &&
                                     entry.State is EntityState.Added or EntityState.Modified))
        {
            entry.Property("Version").CurrentValue = Guid.NewGuid();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BookingsDbContext).Assembly);
        modelBuilder.Entity<PendingSeatCommand>(builder =>
        {
            builder.ToTable("booking_seat_command_outbox");
            builder.HasKey(item => item.Id);
            builder.Property(item => item.Id).HasColumnName("id");
            builder.Property(item => item.BookingId).HasColumnName("booking_id");
            builder.Property(item => item.EventId).HasColumnName("event_id");
            builder.Property(item => item.Cancel).HasColumnName("cancel");
            builder.Property(item => item.CheckCompletion).HasColumnName("check_completion").HasDefaultValue(false);
            builder.Property(item => item.CreatedAt).HasColumnName("created_at");
            builder.HasIndex(item => new { item.CreatedAt, item.Id });
        });
    }
}
