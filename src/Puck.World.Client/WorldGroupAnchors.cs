using System.Numerics;
using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>
/// Resolves every <see cref="WorldAnchor.Group"/> once per frame into its smoothed <c>(Centroid, Spread)</c> — the
/// establishing-shot anchor's live pose. The centroid is exponentially smoothed at the anchor's <c>SmoothRate</c> against
/// the presentation delta and seeded un-smoothed on first resolve (so a camera does not fly in from the origin); the
/// spread (mean distance from the centroid) is what <see cref="WorldCameraProgramOp.Offset"/>'s
/// <see cref="WorldCameraProgramOp.Offset.SpreadPullback"/> consumes to widen as the group scatters.
/// Presentation-only, client-side, no simulation feedback.
/// </summary>
public sealed class WorldGroupAnchors {
    private Vector3 m_centroid;
    private float m_spread;
    private bool m_seeded;

    /// <summary>The un-smoothed centroid + spread of a group's active members (empty set → origin, zero spread) — the
    /// one-shot resolve a binder-filmed group camera seeds from.</summary>
    /// <param name="group">The group anchor.</param>
    /// <param name="client">The pose source.</param>
    /// <param name="maxPopulation">The entity-table ceiling.</param>
    /// <returns>The raw centroid and spread.</returns>
    public static (Vector3 Centroid, float Spread) ComputeRaw(WorldAnchor.Group group, WorldClient client, int maxPopulation) {
        var sum = Vector3.Zero;
        var count = 0;

        if (group.Indices is { } indices) {
            foreach (var index in indices) {
                if (
                    (((uint)index) < ((uint)maxPopulation)) &&
                    client.IsActive(index: index)
                ) {
                    sum += client.Position(index: index);
                    count++;
                }
            }
        } else {
            // Every active body: the client's live bodies, in the ascending order a walk of the capacity read them in.
            foreach (var index in client.LiveBodies) {
                if ((index < maxPopulation) && client.IsActive(index: index)) {
                    sum += client.Position(index: index);
                    count++;
                }
            }
        }

        if (count == 0) {
            return (Vector3.Zero, 0f);
        }

        var centroid = (sum / count);
        var spread = 0f;

        if (group.Indices is { } members) {
            foreach (var index in members) {
                if (
                    (((uint)index) < ((uint)maxPopulation)) &&
                    client.IsActive(index: index)
                ) {
                    spread += Vector3.Distance(
                        value1: client.Position(index: index),
                        value2: centroid
                    );
                }
            }
        } else {
            foreach (var index in client.LiveBodies) {
                if ((index < maxPopulation) && client.IsActive(index: index)) {
                    spread += Vector3.Distance(
                        value1: client.Position(index: index),
                        value2: centroid
                    );
                }
            }
        }

        return (centroid, (spread / count));
    }
    /// <summary>Resolves one camera's group anchor with smoothing. Its first resolve seeds from the raw pose.</summary>
    /// <param name="group">The group anchor.</param>
    /// <param name="client">The pose source (entity positions + active mask).</param>
    /// <param name="maxPopulation">The entity-table ceiling.</param>
    /// <param name="deltaSeconds">The presentation delta since the last resolve.</param>
    /// <returns>The smoothed centroid and spread.</returns>
    public (Vector3 Centroid, float Spread) Resolve(WorldAnchor.Group group, WorldClient client, int maxPopulation, float deltaSeconds) {
        var (rawCentroid, rawSpread) = ComputeRaw(
            client: client,
            group: group,
            maxPopulation: maxPopulation
        );

        var alpha = (!m_seeded ? 1f : FirstOrderLag.Alpha(
            rate: group.SmoothRate,
            deltaSeconds: deltaSeconds
        ));

        m_centroid = Vector3.Lerp(
            amount: alpha,
            value1: m_centroid,
            value2: rawCentroid
        );
        m_spread += ((rawSpread - m_spread) * alpha);
        m_seeded = true;
        return (m_centroid, m_spread);
    }
}
