using System.Text.Json.Serialization;

namespace Practicum.Contracts;

public sealed record BookingSeatResult(Guid BookingId, Guid EventId, [property: JsonRequired] bool Reserved, bool Completed = false);
