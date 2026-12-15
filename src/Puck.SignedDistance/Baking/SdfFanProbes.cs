using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SignedDistance.Baking;

/// <summary>
/// A closed mesh's face checks in index order. An indexed field can answer them in batches before
/// <see cref="SdfContour.BeginSettleFans"/> visits the uncertain faces with its fixed evaluator.
/// The vertices, indices and welds stay unchanged until the last answer lands.
/// </summary>
public sealed class SdfFanProbes {
    /// <summary>The number of samples per face, its centre and either side along the geometric normal.</summary>
    public const int RowsPerFace = 3;
    /// <summary>The most faces held in one request, limiting the points to 768 KiB.</summary>
    public const int Window = 16384;

    private readonly ReadOnlyMemory<Vector3> m_vertices;
    private readonly ReadOnlyMemory<uint> m_indices;
    private readonly ReadOnlyMemory<int> m_sites;
    private readonly OwnedBuffer<Vector4> m_points;
    private readonly OwnedBuffer<int> m_review;
    private readonly float m_cell;
    private int m_written;
    private int m_answered;
    private bool m_taken;
    private bool m_ready;

    /// <summary>Allocates one point window and the ordered list the correction pass reuses.</summary>
    /// <param name="vertices">The final mesh's positions, including every shading copy.</param>
    /// <param name="indices">The final triangle list, three indices per face.</param>
    /// <param name="sites">The representative of each welded position.</param>
    /// <param name="cell">The smallest cell spacing in metres.</param>
    /// <param name="scope">The cut's workspace, held across dispatches and released even on cancellation.</param>
    public SdfFanProbes(ReadOnlyMemory<Vector3> vertices, ReadOnlyMemory<uint> indices, ReadOnlyMemory<int> sites,
        float cell, RentedScope scope) {
        ArgumentNullException.ThrowIfNull(scope);
        if (indices.Length % 3 != 0 || sites.Length != vertices.Length || !(cell > 0f)) {
            throw new ArgumentException("Fan probes need a welded triangle mesh and positive spacing.");
        }
        (m_vertices, m_indices, m_sites, m_cell) = (vertices, indices, sites, cell);
        TapSpacing = (float)SdfContourRims.Spacing(cell);
        m_points = scope.RentList<Vector4>(RowsPerFace * Math.Min(Window, indices.Length / 3));
        m_review = scope.RentList<int>(indices.Length / 3);
    }

    /// <summary>The same local gradient spacing used in the CPU check.</summary>
    public float TapSpacing { get; }
    /// <summary>Whether every face has been answered.</summary>
    public bool Complete => m_answered == m_indices.Length / 3;
    /// <summary>The centres and their two neighbouring probes once a window is ready.</summary>
    public ReadOnlyMemory<Vector4> Points => m_ready ? m_points.Memory : default;
    /// <summary>The number of answered faces so far that require a fixed-point check.</summary>
    public int Uncertain => m_review.Length;

    private (Vector3 A, Vector3 B, Vector3 C) Face(int index) {
        var face = m_indices.Span.Slice(3 * index, 3);
        var vertices = m_vertices.Span;
        var sites = m_sites.Span;
        return (vertices[sites[(int)face[0]]], vertices[sites[(int)face[1]]], vertices[sites[(int)face[2]]]);
    }

    /// <summary>Fills one window, with resume points between runs of faces. Answer the window before filling another.</summary>
    /// <param name="budget">The worker's current unit.</param>
    /// <returns>Whether the window is ready.</returns>
    public bool Prepare(WorkBudget budget) {
        if (Complete || m_ready) {
            throw new InvalidOperationException("The previous fan window has not been consumed or the mesh has ended.");
        }
        var end = Math.Min(m_indices.Length / 3, m_answered + Window);
        while (m_written < end) {
            var (a, b, c) = Face(m_written);
            var centre = FixedVector3.FromVector3((a + b + c) / 3f).ToVector3();
            var area = Vector3.Cross(b - a, c - a);
            var length = area.Length();
            var step = length > 0f && float.IsFinite(length) ? (area / length) * TapSpacing : Vector3.Zero;
            m_points.Add(new(centre, 1f));
            m_points.Add(new(centre - step, 1f));
            m_points.Add(new(centre + step, 1f));
            m_written++;
            if ((m_written & 255) == 0 && budget.Spent) { break; }
        }
        m_ready = m_written == end;
        return m_ready;
    }

    /// <summary>Consumes the next complete triples of sample rows, retaining every uncertain face for the CPU.</summary>
    /// <param name="values">Field values in submission order.</param>
    /// <param name="gradients">Unnormalized gradients in the same local frame.</param>
    public void Answer(ReadOnlySpan<float> values, ReadOnlySpan<Vector3> gradients) {
        if (!m_ready || values.Length != gradients.Length || values.IsEmpty || values.Length % RowsPerFace != 0 ||
            values.Length / RowsPerFace > m_written - m_answered) {
            throw new ArgumentException("A fan answer must cover whole faces of the current window.");
        }
        for (var i = 0; i < values.Length; i += RowsPerFace) {
            var (a, b, c) = Face(m_answered);
            var area = Vector3.Cross(b - a, c - a);
            // A sharp edge can pick a different winning branch after rounding. Require increasing
            // distance and an unambiguous outward slope at the centre and on both sides of the face.
            if (!float.IsFinite(values[i + 1]) || !float.IsFinite(values[i + 2]) ||
                !(values[i + 1] < values[i] && values[i] < values[i + 2]) ||
                !Outward(area, gradients[i]) || !Outward(area, gradients[i + 1]) || !Outward(area, gradients[i + 2])) {
                m_review.Add(m_answered);
            }
            m_answered++;
        }
        if (m_answered == m_written) {
            m_ready = false;
            if (Complete) { m_points.Free(); }
            else { m_points.Clear(); }
        }
    }

    private static bool Outward(Vector3 area, Vector3 gradient) {
        var dot = Vector3.Dot(area, gradient);
        var slope = gradient.LengthSquared();
        // A slope as weak as one quantization step over the minimum eight-step stencil is uncertain.
        return dot > 0f && float.IsFinite(dot) && slope > 0.015625f &&
            dot * dot > SdfContour.CreaseCosine * SdfContour.CreaseCosine * area.LengthSquared() * slope;
    }

    internal OwnedBuffer<int> Take(ReadOnlyMemory<Vector3> vertices, ReadOnlyMemory<uint> indices, ReadOnlyMemory<int> sites, float cell) {
        if (!Complete || m_taken || !m_vertices.Equals(vertices) || !m_indices.Equals(indices) ||
            !m_sites.Equals(sites) || m_cell != cell) {
            throw new InvalidOperationException("Only the fully answered fan check for this mesh can be consumed.");
        }
        m_taken = true;
        return m_review;
    }
}
