using System.Text.Json.Serialization;

namespace Practicum.Contracts;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "command")]
[JsonDerivedType(typeof(ReserveSeats), "reserve")]
[JsonDerivedType(typeof(ReleaseSeats), "release")]
[JsonDerivedType(typeof(CheckBookingCompletion), "check-completion")]
public abstract record BookingSeatCommand(Guid BookingId, Guid EventId);

public sealed record ReserveSeats(Guid BookingId, Guid EventId) : BookingSeatCommand(BookingId, EventId);

public sealed record ReleaseSeats(Guid BookingId, Guid EventId) : BookingSeatCommand(BookingId, EventId);

public sealed record CheckBookingCompletion(Guid BookingId, Guid EventId) : BookingSeatCommand(BookingId, EventId);
