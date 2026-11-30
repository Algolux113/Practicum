using Practicum.Events.Application.DTOs;
using Practicum.Events.Domain.Models;

namespace Practicum.UnitTests;

internal static class EventTestMapping
{
    internal static EventDTO ToDto(this Event eventItem) => new()
    {
        Title = eventItem.Title, Description = eventItem.Description,
        StartAt = eventItem.StartAt, EndAt = eventItem.EndAt, TotalSeats = eventItem.TotalSeats
    };
}
