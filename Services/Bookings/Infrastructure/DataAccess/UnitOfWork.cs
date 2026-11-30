using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Practicum.Bookings.Infrastructure.DataAccess;

public sealed class UnitOfWork(BookingsDbContext context) : IUnitOfWork
{
    private const int MaxAttempts = 20;

    public async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
                var result = await operation();
                if (context.ChangeTracker.HasChanges())
                    await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Перечитываем бронь и повторяем операцию после конфликта версий.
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
