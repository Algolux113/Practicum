namespace Practicum.Events.Application.Interfaces;

/// <summary>
/// Выполняет операцию и фиксирует все её изменения до возврата результата.
/// Внешние транзакции не поддерживаются.
/// При ошибке несохранённые изменения операции отбрасываются.
/// Операция может выполняться повторно при конкурентном изменении данных;
/// внутри неё допускаются только изменения через порты текущей единицы работы.
/// </summary>
public interface IUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default);
}
