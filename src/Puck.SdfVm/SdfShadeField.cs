using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// One lattice row a frame's shade programs read with <c>field</c>, as the frame carries it: the lattice's shape and the
/// row's values, which a residency's tables pack into the frame's sampled table (<see cref="SdfFrameSampled.TableFieldBaseWord"/>)
/// and the shade stage samples by the read's key (<c>sdfShadeField</c>). The shape is immutable and the float values
/// come from the live delivered row.
/// </summary>
public sealed class SdfShadeField {
    /// <summary>Initializes a new instance of the <see cref="SdfShadeField"/> class.</summary>
    /// <param name="name">The name the reads write (<c>row</c>, or <c>region/row</c>), whose key they find it by.</param>
    /// <param name="origin">The lattice's minimum corner, in world metres.</param>
    /// <param name="cell">The lattice's cell edge, in metres.</param>
    /// <param name="columns">The lattice's cells along X.</param>
    /// <param name="layers">The lattice's cells along Y.</param>
    /// <param name="rows">The lattice's cells along Z.</param>
    /// <param name="values">The live row, one value per cell, X fastest, then the layers, then Z.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space, or <paramref name="values"/>
    /// does not hold one value a cell.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cell"/> is not positive, or a count is below one.</exception>
    public SdfShadeField(string name, Vector3 origin, float cell, int columns, int layers, int rows, IGpuFloatRows values) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: name);
        ArgumentNullException.ThrowIfNull(argument: values);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: cell);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: columns, other: 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: layers, other: 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: rows, other: 1);
        CellCount = checked(((columns * layers) * rows));
        using var read = values.EnterRead();

        if (values.Values.Length != CellCount) { throw new ArgumentException(message: "A shade field holds one value a cell.", paramName: nameof(values)); }
        Name = name;
        Key = SdfShadeOps.NameKey(name: name);
        Origin = origin;
        Cell = cell;
        Columns = columns;
        Layers = layers;
        Rows = rows;
        Values = values;
    }

    /// <summary>Gets the name the reads write.</summary>
    public string Name { get; }
    /// <summary>Gets the key the reads find the field by (<see cref="SdfShadeOps.NameKey"/>).</summary>
    public uint Key { get; }
    /// <summary>Gets the lattice's minimum corner, in world metres.</summary>
    public Vector3 Origin { get; }
    /// <summary>Gets the lattice's cell edge, in metres.</summary>
    public float Cell { get; }
    /// <summary>Gets the lattice's cells along X.</summary>
    public int Columns { get; }
    /// <summary>Gets the lattice's cells along Y.</summary>
    public int Layers { get; }
    /// <summary>Gets the lattice's cells along Z.</summary>
    public int Rows { get; }
    /// <summary>Gets the number of cells.</summary>
    public int CellCount { get; }
    /// <summary>Gets the live cell view.</summary>
    public IGpuFloatRows Values { get; }

    /// <summary>Writes the field's header into the table, its values starting at <paramref name="valuesWord"/>.</summary>
    /// <param name="header">The <see cref="SdfFrameSampled.FieldHeaderWords"/> words of its header.</param>
    /// <param name="valuesWord">The word its values start at, from the table's start.</param>
    public void WriteHeader(Span<uint> header, int valuesWord) {
        var floats = MemoryMarshal.Cast<uint, float>(span: header);

        header[SdfFrameSampled.FieldKeyWord] = Key;
        header[SdfFrameSampled.FieldValuesWord] = (uint)valuesWord;
        header[SdfFrameSampled.FieldColumnsWord] = (uint)Columns;
        header[SdfFrameSampled.FieldRowsWord] = (uint)Rows;
        header[SdfFrameSampled.FieldLayersWord] = (uint)Layers;
        floats[SdfFrameSampled.FieldOriginWord] = Origin.X;
        floats[SdfFrameSampled.FieldOriginWord + 1] = Origin.Y;
        floats[SdfFrameSampled.FieldOriginWord + 2] = Origin.Z;
        floats[SdfFrameSampled.FieldCellWord] = Cell;
    }
}
