using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.SignedDistance;

/// <summary>An expression node in an authored CPU/deterministic spatial program (for example a procedural placement
/// density, scale, orientation, or material-variant mask).</summary>
/// <param name="Op">The spatial operation name.</param>
/// <param name="Args">Child operand expressions.</param>
/// <param name="Name">Named input or component selector.</param>
/// <param name="Number">Scalar floating-point literal compiled to fixed point.</param>
/// <param name="UInt">Unsigned 32-bit integer literal.</param>
/// <param name="Vector">Vector literal (2 to 4 components).</param>
/// <param name="FieldName">Optional field region topology name when reading a field lattice.</param>
/// <param name="ColumnName">Referenced field row name when reading a field lattice.</param>
public sealed record SdfSpatialExpression(
    [property: DocumentText("The spatial operation name.")] string Op,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SdfSpatialExpression>? Args = null,
    [property: DocumentText("Named input or component selector.")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Number = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? UInt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<float>? Vector = null,
    [property: DocumentText("Optional field region topology name.")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FieldName = null,
    [property: DocumentText("Referenced field row name.")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ColumnName = null
);
/// <summary>One named output expression in an <see cref="SdfSpatialProgramDefinition"/>.</summary>
/// <param name="Name">Spatial program output name (<c>density</c>, <c>scale</c>, <c>yaw</c>, <c>tilt</c>, <c>variant</c>, <c>materialOffset</c>, or <c>offset</c>).</param>
/// <param name="Value">The expression computing that output.</param>
public sealed record SdfSpatialOutput(
    [property: DocumentText("Spatial program output name (density, scale, yaw, tilt, variant, materialOffset, offset).")] string Name,
    SdfSpatialExpression Value
);
/// <summary>A serialized deterministic spatial program definition, compiled by <see cref="FixedSpatialProgram"/>
/// for pure fixed-point evaluation at placement, scatter, and query time.</summary>
/// <param name="Name">Authored spatial program label.</param>
/// <param name="Outputs">Named output expressions.</param>
/// <param name="MaxSteps">Instruction execution ceiling per sample evaluation.</param>
public sealed record SdfSpatialProgramDefinition(
    [property: DocumentText("Authored spatial program name.")] string Name,
    IReadOnlyList<SdfSpatialOutput> Outputs,
    int MaxSteps = 256
);
