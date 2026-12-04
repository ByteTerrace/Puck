using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.State;

/// <summary>How a vector space's vectors are admitted, compared and combined.</summary>
[JsonConverter(typeof(StrictEnumConverter<VectorMetric>))]
public enum VectorMetric {
    /// <summary>Each vector is a meaning: a unit direction of length 127 that an embedding model produced, compared by
    /// cosine similarity or dot product, with combinations renormalized to unit length.</summary>
    Cosine,
    /// <summary>Each vector is a position: components in the author's units, quantized by the space's scale, compared
    /// by squared Euclidean distance, with combinations taken as weighted means. Any in-range vector is admitted,
    /// the origin included.</summary>
    Euclidean,
}
