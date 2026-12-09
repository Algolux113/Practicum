using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Infrastructure.DataAccess;
using Practicum.Contracts;

namespace Practicum.Bookings.Infrastructure.Hosting;

internal sealed class BookingOutboxPublisher(
    IServiceScopeFactory scopeFactory,
    IBookingMessagePublisher publisher,
    ILogger<BookingOutboxPublisher> logger) : BackgroundService
{
    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(1);
    private const int DispatchBatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollingInterval);
        try
        {
            do
            {
                await PublishSeatCommandsAsync(stoppingToken);
                await PublishSavedConfirmationsAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Завершение работы приложения.
        }
    }

    private async Task PublishSeatCommandsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<BookingsDbContext>();
            var commands = await context.PendingSeatCommands.AsNoTracking()
                .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id)
                .Take(DispatchBatchSize).ToListAsync(cancellationToken);
            foreach (var command in commands)
            {
                BookingSeatCommand message = command switch
                {
                    { Cancel: true } => new ReleaseSeats(command.BookingId, command.EventId),
                    { CheckCompletion: true } => new CheckBookingCompletion(command.BookingId, command.EventId),
                    _ => new ReserveSeats(command.BookingId, command.EventId)
                };
                await publisher.PublishAsync(message, cancellationToken);
                await context.PendingSeatCommands.Where(item => item.Id == command.Id)
                    .ExecuteDeleteAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Не удалось отправить команды бронирования. Отправка будет повторена.");
        }
    }

    private async Task PublishSavedConfirmationsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<BookingsDbContext>();
            var confirmations = await context.PendingConfirmations.AsNoTracking()
                .OrderBy(message => message.ConfirmedAt)
                .ThenBy(message => message.BookingId)
                .Take(DispatchBatchSize)
                .ToListAsync(cancellationToken);

            foreach (var message in confirmations)
            {
                await publisher.PublishAsync(new BookingConfirmed(
                    message.BookingId, message.EventId, message.UserId,
                    message.SeatCount, message.ConfirmedAt), cancellationToken);

                // После подтверждения Kafka запись больше не нужна для повторной отправки.
                await context.PendingConfirmations.Where(item => item.BookingId == message.BookingId)
                    .ExecuteDeleteAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Не удалось отправить подтверждения в Kafka. Отправка будет повторена.");
        }
    }
}
