using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Domain.Models;
using Practicum.Bookings.Infrastructure.DataAccess;
using Practicum.Contracts;

namespace Practicum.Bookings.Infrastructure.Hosting;

internal sealed class BookingReconciliationWorker(
    IServiceScopeFactory scopeFactory, ILogger<BookingReconciliationWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private const int BatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ReconcileAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Сверка броней будет повторена.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Завершение работы приложения.
        }
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var legacyCutoff = now - RetryInterval;
        Guid[] ids;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<BookingsDbContext>();
            ids = await context.Bookings.AsNoTracking()
                .Where(b => (b.Status == BookingStatus.Pending || b.Status == BookingStatus.Confirmed) &&
                    (b.NextCheckAt <= now || (b.NextCheckAt == null && b.CreatedAt <= legacyCutoff)))
                .OrderBy(b => b.NextCheckAt ?? b.CreatedAt).ThenBy(b => b.Id)
                .Select(b => b.Id).Take(BatchSize).ToArrayAsync(cancellationToken);
        }

        foreach (var id in ids)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var context = services.GetRequiredService<BookingsDbContext>();
            var repository = services.GetRequiredService<IBookingRepository>();
            var outbox = services.GetRequiredService<IBookingOutbox>();
            await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async () =>
            {
                var booking = await repository.GetForUpdateAsync(id, cancellationToken);
                if (booking is null || booking.Status is not (BookingStatus.Pending or BookingStatus.Confirmed) ||
                    (booking.NextCheckAt ?? booking.CreatedAt.Add(RetryInterval)) > now)
                    return false;

                if (!await context.PendingSeatCommands.AnyAsync(row => row.BookingId == id, cancellationToken))
                {
                    if (booking.Status == BookingStatus.Pending)
                    {
                        logger.LogWarning("Повторяем запрос резерва для незавершённой брони {BookingId}.", id);
                        outbox.Add(new ReserveSeats(id, booking.EventId));
                    }
                    else
                    {
                        outbox.Add(new CheckBookingCompletion(id, booking.EventId));
                    }
                }
                booking.ScheduleCheck(DateTime.UtcNow.Add(RetryInterval));
                return true;
            }, cancellationToken);
        }
    }
}
