using System.Transactions;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Practicum.Events.Infrastructure.DataAccess;

public sealed class UnitOfWork(EventsDbContext context) : IUnitOfWork
{
    private const int MaxAttempts = 20;

    public async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // При внешней транзакции SaveChangesAsync может завершиться раньше её фиксации.
        if (context.Database.IsRelational() &&
            (context.Database.CurrentTransaction is not null || Transaction.Current is not null ||
             context.Database.GetEnlistedTransaction() is not null))
        {
            throw new InvalidOperationException("Единица работы Events не поддерживает внешние транзакции.");
        }

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await operation();
                cancellationToken.ThrowIfCancellationRequested();
                if (context.ChangeTracker.HasChanges())
                    await context.SaveChangesAsync(cancellationToken);
                return result;
            }
            catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException ||
                ex.InnerException is PostgresException
                {
                    SqlState: PostgresErrorCodes.UniqueViolation,
                    ConstraintName: EventsDbContext.BookingConfirmationKey or EventsDbContext.BookingSeatKey
                        or EventsDbContext.BookingSeatResultKey
                })
            {
                // Повторяем операцию после конфликта версий или конкурентной доставки подтверждения.
                context.ChangeTracker.Clear();
                if (attempt >= MaxAttempts)
                    throw new ConcurrencyConflictException();
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1, 25) * attempt), cancellationToken);
            }
            catch
            {
                context.ChangeTracker.Clear();
                throw;
            }
        }
    }
}
