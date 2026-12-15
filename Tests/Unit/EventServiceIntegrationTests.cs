using Microsoft.EntityFrameworkCore;
using Moq;
using Practicum.Events.Application.Cache;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Application.Services;
using Practicum.Events.Infrastructure.DataAccess;
using Practicum.Events.Infrastructure.DataAccess.Repositories;

namespace Practicum.UnitTests;

public partial class EventServiceIntegrationTests : IDisposable
{
    private readonly DbContextOptions<EventsDbContext> _options =
        new DbContextOptionsBuilder<EventsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private EventsDbContext? _context;

    private IEventService CreateEventService()
    {
        _context ??= new EventsDbContext(_options);
        return new EventService(new EventRepository(_context), new UnitOfWork(_context), new(Mock.Of<ICacheService>()));
    }

    private async Task ReserveSeatsAsync(Guid eventId, int count)
    {
        await using var context = new EventsDbContext(_options);
        var item = await context.Events.SingleAsync(item => item.Id == eventId);
        Assert.True(item.TryReserveSeats(count));
        await context.SaveChangesAsync();
    }

    public void Dispose() => _context?.Dispose();
}
