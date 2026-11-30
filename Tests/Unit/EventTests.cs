using Practicum.Events.Domain.Exceptions;
using Practicum.Events.Domain.Models;

namespace Practicum.UnitTests;

public sealed class EventTests
{
    private static readonly DateTime Start = new(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Delete_RejectsOccupiedEventUntilSeatsAreReleased()
    {
        var item = Event.Create("Событие", null, Start, Start.AddHours(1), 2);
        Assert.True(item.TryReserveSeats());

        Assert.Throws<EventHasReservationsException>(item.Delete);
        Assert.False(item.IsDeleted);

        item.ReleaseSeats();
        item.Delete();
        Assert.True(item.IsDeleted);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CreateAndSeatOperations_RejectNonPositiveCounts(int count)
    {
        Assert.Throws<ValidationException>(() => Event.Create("Событие", null, Start, Start.AddHours(1), count));
        var item = Event.Create("Событие", null, Start, Start.AddHours(1), 3);

        Assert.Throws<ValidationException>(() => item.TryReserveSeats(count));
        Assert.Throws<ValidationException>(() => item.ReleaseSeats(count));
        Assert.Equal(3, item.AvailableSeats);
    }

    [Fact]
    public void Release_LargeCountClampsAtCapacity()
    {
        var item = Event.Create("Событие", null, Start, Start.AddHours(1), 3);
        Assert.True(item.TryReserveSeats());
        item.ReleaseSeats(int.MaxValue);
        Assert.Equal(3, item.AvailableSeats);
    }

    [Fact]
    public void Reservation_UsesOnlyAvailableSeats()
    {
        var item = Event.Create("Событие", null, Start, Start.AddHours(1), 3);

        Assert.True(item.TryReserveSeats(2));
        Assert.False(item.TryReserveSeats(2));
        Assert.Equal(1, item.AvailableSeats);
    }

    [Fact]
    public void Update_WhenCapacityIsBelowReservedSeats_PreservesEvent()
    {
        var item = Event.Create("Исходное", null, Start, Start.AddHours(1), 4);
        item.TryReserveSeats(3);

        Assert.Throws<ValidationException>(() =>
            item.Update("Новое", null, Start.AddDays(1), Start.AddDays(2), 2));

        Assert.Equal("Исходное", item.Title);
        Assert.Equal(Start, item.StartAt);
        Assert.Equal(4, item.TotalSeats);
        Assert.Equal(1, item.AvailableSeats);
    }

    [Fact]
    public void Update_WhenCapacityIncreases_PreservesReservedSeats()
    {
        var item = Event.Create("Событие", null, Start, Start.AddHours(1), 4);
        item.TryReserveSeats(3);

        item.Update(item.Title, null, Start, Start.AddHours(1), 6);

        Assert.Equal(6, item.TotalSeats);
        Assert.Equal(3, item.AvailableSeats);
    }
}
