namespace Puck.World.Client;

/// <summary>How a state read converts the cell it reads for its consumers: the conversion a presentation manifest
/// records for each read (<see cref="WorldPresentationManifest"/>) and a mirror slot reads it with.</summary>
public enum WorldStateConversion : byte {
    /// <summary>An Int, Fixed or Bool cell read as a number (Bool reads 0 or 1); any other kind reads no number.</summary>
    Number,

    /// <summary>A Text cell holding a <c>#RRGGBB</c> or <c>#RRGGBBAA</c> color.</summary>
    Color,

    /// <summary>A whole keyed row read as numbers, cell <c>i</c> at element <c>i</c> (<see cref="WorldBoundRow"/>), as
    /// stored or eased per cell by the binding's target flag; an absent or non-numeric cell reads zero.</summary>
    Row,
}
