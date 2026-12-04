using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Puck.State;

/// <summary>Declares one vector embedding space with its model, revision, and component dimensions.</summary>
/// <remarks>The model, revision, and dimensions are the space's <see cref="EmbeddingIdentity"/>, which
/// <see cref="Identity"/> carries; a document spells them flat beside the name, and <see cref="ExtendJson"/> is the
/// serializer modifier that spells them.</remarks>
/// <param name="Name">The stable space name, unique within the section.</param>
/// <param name="Identity">The model, revision, and component dimensions of the space's vectors.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StateSpace(
    [property: DocumentText("a space name declares a vector embedding space local to the document")] CellName Name,
    [property: JsonIgnore] EmbeddingIdentity Identity
) {
    /// <summary>The maximum character length of a space name.</summary>
    public const int MaxNameLength = 128;

    /// <summary>Gets how the space's vectors are admitted, compared and combined; <see cref="VectorMetric.Cosine"/>
    /// unless the document names another.</summary>
    [DocumentText("cosine (meanings: unit vectors an embedding model produced) or euclidean (positions in the author's units, quantized by scale)")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public VectorMetric Metric { get; init; }

    /// <summary>Gets the size of one component step of a <see cref="VectorMetric.Euclidean"/> space, in the author's
    /// own units: a component holds a value in [-127, 127] steps, so a coordinate spans ±127 × scale. Required and
    /// positive for a Euclidean space; absent for a cosine one. Typed <see cref="decimal"/> so a document number reads
    /// exactly; the engine computes with <see cref="ScaleRaw"/>.</summary>
    [DocumentText("the size of one component step, in the author's units; a coordinate spans ±127 × scale")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Scale { get; init; }

    /// <summary>Gets <see cref="Scale"/> as raw Q48.16 bits, as <see cref="Puck.Maths.FixedQ4816"/> parses its decimal
    /// spelling, or zero when no scale is declared or it does not parse.</summary>
    [JsonIgnore]
    public long ScaleRaw => ((Scale is { } scale) &&
        Puck.Maths.FixedQ4816.TryParse(s: scale.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), provider: System.Globalization.CultureInfo.InvariantCulture, result: out var raw)
        ? raw.Value
        : 0L);

    /// <summary>Initializes a space from its document spelling.</summary>
    /// <param name="name">The stable space name, unique within the section.</param>
    /// <param name="model">The model name, non-empty and at most <see cref="EmbeddingIdentity.MaxModelLength"/> characters,
    /// for a cosine space; absent for a Euclidean space, which embeds nothing.</param>
    /// <param name="revision">The model revision, non-empty and at most <see cref="EmbeddingIdentity.MaxRevisionLength"/>
    /// characters, for a cosine space; absent for a Euclidean space.</param>
    /// <param name="dimensions">The component dimension count, in
    /// [<see cref="StateCapacity.MinVectorDimensions"/>, <see cref="StateCapacity.MaxVectorDimensions"/>].</param>
    [JsonConstructor]
    public StateSpace(CellName name, string? model, string? revision, int dimensions) : this(
        Identity: new EmbeddingIdentity(
            Dimensions: dimensions,
            Model: (model ?? string.Empty),
            Revision: (revision ?? string.Empty)
        ),
        Name: name
    ) { }

    /// <summary>Returns whether a vector of this space and one of <paramref name="other"/> may be compared or combined:
    /// the same metric, the same scale and the same identity. Names take no part.</summary>
    /// <param name="other">The other space.</param>
    /// <returns><see langword="true"/> when both spaces hold the same kind of vector.</returns>
    public bool SameKind(StateSpace other) {
        ArgumentNullException.ThrowIfNull(argument: other);

        return ((Metric == other.Metric) && (Scale == other.Scale) && (Identity == other.Identity));
    }

    /// <summary>Returns the largest whole number of squared component steps that lies within a distance in this
    /// Euclidean space's units: floor((distance / scale)²), computed exactly on the raw bits.</summary>
    /// <param name="distance">The distance, in the author's units; at least zero.</param>
    /// <returns>The squared steps, saturated at <see cref="long.MaxValue"/>.</returns>
    /// <exception cref="InvalidOperationException">The space is not Euclidean.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="distance"/> is negative.</exception>
    public long SquaredStepsWithin(Puck.Maths.FixedQ4816 distance) {
        var scale = RequireScale();

        ArgumentOutOfRangeException.ThrowIfNegative(value: distance.Value, paramName: nameof(distance));

        var steps = (((UInt128)(ulong)distance.Value * (ulong)distance.Value) / ((UInt128)(ulong)scale * (ulong)scale));

        return ((steps > long.MaxValue) ? long.MaxValue : (long)steps);
    }

    /// <summary>Returns the distance, in this Euclidean space's units, that a squared step count stands for:
    /// √squaredSteps × scale.</summary>
    /// <param name="squaredSteps">The exact squared distance in component steps; at least zero.</param>
    /// <returns>The distance in the author's units.</returns>
    /// <exception cref="InvalidOperationException">The space is not Euclidean.</exception>
    public Puck.Maths.FixedQ4816 Distance(long squaredSteps) =>
        (Puck.Maths.FixedQ4816.Sqrt(value: Puck.Maths.FixedQ4816.FromInteger(value: squaredSteps)) * Puck.Maths.FixedQ4816.FromRawBits(value: RequireScale()));

    /// <summary>Quantizes positions in this Euclidean space's units into signed 8-bit component steps: each value
    /// divided by the scale, rounded half to even, exactly on the raw bits.</summary>
    /// <param name="rawValues">The positions' raw Q48.16 bits, one per dimension.</param>
    /// <param name="destination">The destination components; as long as <paramref name="rawValues"/>.</param>
    /// <returns><see langword="true"/> when every step lies in [-127, 127]; otherwise <see langword="false"/>.</returns>
    /// <exception cref="InvalidOperationException">The space is not Euclidean.</exception>
    public bool TryQuantize(ReadOnlySpan<long> rawValues, Span<sbyte> destination) =>
        Puck.Maths.SignedByteVectorFunctions.TryDivideRounded(components: rawValues, destination: destination, divisor: RequireScale());

    private long RequireScale() => (((Metric == VectorMetric.Euclidean) && (ScaleRaw is > 0L and var scale))
        ? scale
        : throw new InvalidOperationException(message: $"Space '{Name}' is not a euclidean space with a scale."));

    /// <summary>Adds one refusal for each declaration field outside its limit: a cosine space's identity, or a
    /// Euclidean space's dimensions, positive scale and absent model and revision.</summary>
    /// <param name="path">The document path of the declaration.</param>
    /// <param name="refusals">The collection each refusal is added to.</param>
    /// <returns><see langword="true"/> when no refusal was added; otherwise <see langword="false"/>.</returns>
    public bool TryValidate(string path, ICollection<string> refusals) {
        ArgumentNullException.ThrowIfNull(argument: path);
        ArgumentNullException.ThrowIfNull(argument: refusals);

        if (Metric == VectorMetric.Cosine) {
            var valid = Identity.TryValidate(path: path, refusals: refusals);

            if (Scale is not null) {
                refusals.Add(item: $"{path}.scale applies only to a euclidean space; a cosine space's vectors are unit directions.");
                valid = false;
            }

            return valid;
        }

        var admitted = true;

        if ((Identity.Model.Length != 0) || (Identity.Revision.Length != 0)) {
            refusals.Add(item: $"{path} is a euclidean space, which embeds nothing, so it names no model or revision.");
            admitted = false;
        }

        if (Identity.Dimensions is < StateCapacity.MinVectorDimensions or > StateCapacity.MaxVectorDimensions) {
            refusals.Add(item: $"{path}.dimensions {Identity.Dimensions} must be between {StateCapacity.MinVectorDimensions} and {StateCapacity.MaxVectorDimensions}.");
            admitted = false;
        }

        if (ScaleRaw <= 0L) {
            refusals.Add(item: $"{path}.scale is required for a euclidean space and must be positive: the size of one component step in the author's units.");
            admitted = false;
        }

        return admitted;
    }

    /// <summary>Spells a space's <see cref="Identity"/> flat beside its name: the modifier replaces the serializer's
    /// ignored <c>identity</c> slot with one member per identity field, each read from <see cref="Identity"/> and bound
    /// by name to the document constructor's parameter. A resolver that serializes a space installs it; one that does
    /// not has no member to bind <c>model</c>, <c>revision</c> or <c>dimensions</c> to and refuses the type.</summary>
    /// <param name="typeInfo">The type info being resolved; any type other than <see cref="StateSpace"/> is left as
    /// resolved.</param>
    public static void ExtendJson(JsonTypeInfo typeInfo) {
        ArgumentNullException.ThrowIfNull(argument: typeInfo);

        if (typeInfo.Type != typeof(StateSpace)) {
            return;
        }

        var identityName = JsonName(
            member: nameof(Identity),
            typeInfo: typeInfo
        );

        for (var index = (typeInfo.Properties.Count - 1); (index >= 0); index--) {
            if (string.Equals(
                a: typeInfo.Properties[index].Name,
                b: identityName,
                comparisonType: StringComparison.Ordinal
            )) {
                typeInfo.Properties.RemoveAt(index: index);
            }
        }

        AddIdentityMember<string>(
            member: nameof(EmbeddingIdentity.Model),
            read: static space => ((StateSpace)space).Identity.Model,
            typeInfo: typeInfo
        );
        AddIdentityMember<string>(
            member: nameof(EmbeddingIdentity.Revision),
            read: static space => ((StateSpace)space).Identity.Revision,
            typeInfo: typeInfo
        );
        AddIdentityMember<int>(
            member: nameof(EmbeddingIdentity.Dimensions),
            read: static space => ((StateSpace)space).Identity.Dimensions,
            typeInfo: typeInfo
        );
    }

    // Built through the source generator's own metadata path, which needs no runtime code generation. The member's
    // attribute provider is the identity field it reads, so a walk over the resolved metadata (the world model's
    // shape, the schema's descriptions) names that field rather than a member StateSpace lacks.
    private static void AddIdentityMember<T>(JsonTypeInfo typeInfo, string member, Func<object, T?> read) {
        var provider = typeof(EmbeddingIdentity).GetProperty(name: member)!;
        var property = JsonMetadataServices.CreatePropertyInfo(
            options: typeInfo.Options,
            propertyInfo: new JsonPropertyInfoValues<T> {
                AttributeProviderFactory = () => provider,
                DeclaringType = typeof(StateSpace),
                Getter = read,
                IsProperty = true,
                IsPublic = true,
                IsVirtual = false,
                PropertyName = member,
            }
        );

        // A cosine space writes every identity field; a Euclidean space embeds nothing, so its empty model and
        // revision are left out rather than written as values its validation refuses.
        property.IsGetNullable = false;
        property.IsSetNullable = (typeof(T) == typeof(string));
        if (typeof(T) == typeof(string)) {
            property.ShouldSerialize = static (_, value) => !string.IsNullOrEmpty(value: (string?)value);
        }
        typeInfo.Properties.Add(item: property);
    }
    private static string JsonName(JsonTypeInfo typeInfo, string member) =>
        (typeInfo.Options.PropertyNamingPolicy?.ConvertName(name: member) ?? member);
}
