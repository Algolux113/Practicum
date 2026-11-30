using Practicum.Users.Application.Interfaces;
using Practicum.Users.Domain.Exceptions;
using Practicum.Users.Infrastructure.DataAccess.Configurations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Practicum.Users.Infrastructure.DataAccess;

public sealed class UnitOfWork(UsersDbContext context) : IUnitOfWork
{
    private const int MaxAttempts = 20;

    public async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await operation();
                if (context.ChangeTracker.HasChanges())
                    await context.SaveChangesAsync(cancellationToken);
                return result;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Перечитываем пользователя и повторяем операцию после конфликта версий.
                context.ChangeTracker.Clear();
                if (attempt >= MaxAttempts)
                    throw new ConcurrencyConflictException();
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1, 25) * attempt), cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                   {
                       SqlState: PostgresErrorCodes.UniqueViolation,
                       ConstraintName: UserConfiguration.LoginIndexName
                   })
            {
                context.ChangeTracker.Clear();
                throw new LoginAlreadyExistsException();
            }
            catch
            {
                context.ChangeTracker.Clear();
                throw;
            }
        }
    }
}
