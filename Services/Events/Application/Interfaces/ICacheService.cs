namespace Practicum.Events.Application.Interfaces;

/// <summary>Кэш объектов передачи данных. Данные в кэше могут быть устаревшими или отсутствовать.</summary>
public interface ICacheService
{
    /// <summary>Возвращает null при промахе, нечитаемом значении или ожидаемом сбое кэша.</summary>
    /// <exception cref="OperationCanceledException">Вызывающая сторона отменила ожидание.</exception>
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class;

    /// <summary>Сохраняет значение на указанный срок. Ожидаемые сбои кэша журналируются.</summary>
    /// <exception cref="OperationCanceledException">Ожидание отменено. Отправленная команда может выполниться.</exception>
    Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken = default) where T : class;

    /// <summary>Удаляет значение, если оно существует. Ожидаемые сбои кэша журналируются.</summary>
    /// <exception cref="OperationCanceledException">Ожидание отменено. Отправленная команда может выполниться.</exception>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}
