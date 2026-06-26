namespace VrSeats.Core.Seats;

/// <summary>
/// Static composition info for one coach of a train (constant across legs): its number, the
/// physical coach <c>type</c> (e.g. "EDO", "ED") that selects the floorplan SVG, how many decks
/// it has, and its position in the train. Seat geometry is keyed by <see cref="Type"/> + deck,
/// so it is fetched once per type and reused for every train that includes that coach type.
/// </summary>
public sealed record CoachInfo(int Number, string Type, int FloorCount, int Order);
