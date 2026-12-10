using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>One strike meeting a body: what a rule sweeping <c>forEach: strikes()</c> reads.</summary>
/// <param name="Striker">The striker's population index.</param>
/// <param name="Struck">The struck body's population index.</param>
/// <param name="Strike">The strike's name.</param>
/// <param name="Tick">The authority tick the meeting happened in.</param>
/// <param name="Fraction">The fraction of that tick at the first touch, in <c>[0, 1]</c>.</param>
/// <param name="Point">The strike's point nearest the struck body at the touch, in world units.</param>
/// <param name="Normal">The struck body's unit surface normal at the touch, toward the striker.</param>
/// <param name="RelativeVelocity">The strike's centre's velocity less the struck body's over the tick, in world units a
/// second.</param>
/// <param name="Bearing">The signed angle from the struck body's facing to where it was met, about its up, in radians
/// (<see cref="FixedStrikeMeeting.Bearing"/>).</param>
public readonly record struct WorldStrikeWitness(int Striker, int Struck, string Strike, ulong Tick, FixedQ4816 Fraction, FixedVector3 Point,
    FixedVector3 Normal, FixedVector3 RelativeVelocity, FixedQ4816 Bearing);

/// <summary>The strike stage: the one place a strike meets a body. It runs once per authority tick, after the bodies'
/// motion step (<see cref="StepBodies"/>) and before the world's rules, and writes the tick's meetings
/// (<see cref="StrikeWitnesses"/>) and each striker's met table, and nothing else writes either.</summary>
/// <remarks>
/// <para>The invariant: the meetings are a function of the state and the admitted inputs alone. The stage reads the
/// poses and strike clocks every body held as the tick began (<see cref="BeginStrikes"/>) and as its step ended, takes
/// every meeting in fixed point against those poses before any rule writes, and is reached from the authority's tick
/// alone (<c>WorldTick</c>); a client's prediction of its own body steps its strike's clock and meets nothing. The
/// strikes and their met tables ride the body's motion section, so a checkpoint and a replay carry them, and the meetings
/// themselves live for the tick that took them.</para>
/// <para>A strike's sphere runs, over a tick its window is open, from its centre at the striker's starting pose to its
/// centre at the striker's ending pose (<see cref="FixedStrike.Place"/>), and meets every other body's collider on its own
/// path over the tick (<see cref="FixedStrikeContact"/>). The candidates come from one <see cref="FixedSweepGrid"/>
/// over every body's path, queried with the sphere's path box. A strike meets each body once and at most
/// <see cref="WorldBodyStrike.MaxMeetings"/> in all; the tick's meetings are taken in the total order striker, strike,
/// struck body, at most <see cref="WorldStrikes.MaximumPerTick"/> of them.</para>
/// </remarks>
public sealed partial class WorldPopulation {
    private readonly List<WorldStrikeWitness> m_strikeWitnesses = [];
    // Each body's pose and strike clock as the tick began, valid where m_strikeStarted holds the tick's mark.
    private StrikeStart[] m_strikeStarts = [];
    private int[] m_strikeStarted = [];
    private int m_strikeMark;
    private bool m_strikesBegun;
    private FixedSweepGrid? m_strikeGrid;
    private FixedSweepSphere[] m_strikeSpheres = [];
    private int[] m_strikeHits = [];

    private readonly record struct StrikeStart(FixedVector3 Position, FixedQuaternion Orientation, FixedStrike? Strike, ulong Elapsed);

    /// <summary>Gets the strike meetings the latest tick's strike stage took, in their total order: by striker, then
    /// strike name, then struck body. Empty on a tick no strike's window was open.</summary>
    public IReadOnlyList<WorldStrikeWitness> StrikeWitnesses => m_strikeWitnesses;

    /// <summary>Opens the tick's strike stage before the bodies step: clears the last tick's meetings and, when any body
    /// holds a strike, keeps every body's pose and strike clock as the tick begins.</summary>
    public void BeginStrikes() {
        m_strikeWitnesses.Clear();
        m_strikesBegun = false;
        for (var index = 0; (index < m_entries.Length); index++) {
            if (m_entries[index].Active && (m_entries[index].Body is { Strike.IsActive: true })) {
                m_strikesBegun = true;
                break;
            }
        }
        if (!m_strikesBegun) { return; }

        if (m_strikeStarts.Length != m_entries.Length) {
            m_strikeStarts = new StrikeStart[m_entries.Length];
            m_strikeStarted = new int[m_entries.Length];
            m_strikeSpheres = new FixedSweepSphere[m_entries.Length];
            m_strikeHits = new int[m_entries.Length];
            m_strikeGrid = new FixedSweepGrid(capacity: m_entries.Length);
            m_strikeMark = 0;
        }
        m_strikeMark++;
        for (var index = 0; (index < m_entries.Length); index++) {
            if (!m_entries[index].Active || (m_entries[index].Body is not { } body)) { continue; }

            m_strikeStarts[index] = new StrikeStart(Elapsed: body.Strike.ElapsedTicks, Orientation: body.FixedOrientation, Position: body.FixedPosition,
                Strike: body.Strike.Strike);
            m_strikeStarted[index] = m_strikeMark;
        }
    }
    /// <summary>Takes the tick's strike meetings after the bodies step and before the rules: every strike whose window
    /// is open over the tick meets every other body its sphere's path first touches, in fixed point, against the poses
    /// the tick began and ended with.</summary>
    /// <param name="tick">The authority tick being advanced.</param>
    /// <param name="stepTicks">The tick's duration, in engine ticks, positive.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepTicks"/> is zero.</exception>
    public void ResolveStrikes(ulong tick, ulong stepTicks) {
        ArgumentOutOfRangeException.ThrowIfZero(value: stepTicks);
        if (!m_strikesBegun) { return; }

        var grid = m_strikeGrid!;
        var count = 0;

        // Every body with a collider, on its path over the tick: the sphere about its path's middle that holds its
        // collider at either end.
        for (var index = 0; (index < m_entries.Length); index++) {
            if (!m_entries[index].Active || (m_entries[index].Body is not { Collider: not null } body)) { continue; }

            var (start, _) = StartPose(index: index, body: body);
            var end = body.FixedPosition;
            var middle = (start + ((end - start) * Half));

            m_strikeSpheres[count++] = new FixedSweepSphere(
                Center: middle,
                Index: index,
                Radius: ((body.BroadphaseRadius + (middle - start).Length) + PathSlack)
            );
        }
        grid.Rebuild(spheres: m_strikeSpheres.AsSpan(length: count, start: 0));

        for (var striker = 0; (striker < m_entries.Length); striker++) {
            if (m_strikeWitnesses.Count >= WorldStrikes.MaximumPerTick) { break; }
            if (!m_entries[striker].Active || (m_entries[striker].Body is not { } body) || (body.Strike.Strike is not { } strike) ||
                (m_strikeStarted[striker] != m_strikeMark)) {
                continue;
            }

            var began = m_strikeStarts[striker];
            // A strike started this step begins at zero; the tick it started in opens no window.
            var fromElapsed = ((began.Strike == strike) ? began.Elapsed : body.Strike.ElapsedTicks);
            var toElapsed = body.Strike.ElapsedTicks;

            if (!strike.OpensBetween(fromElapsed: fromElapsed, toElapsed: toElapsed) || !body.Strike.CanMeet) { continue; }

            var reach = body.StrikeReach;
            var radius = (strike.Radius * reach);
            var centreStart = FixedStrike.Place(centre: strike.Centre(elapsedTicks: fromElapsed), orientation: began.Orientation, position: began.Position, reach: reach);
            var centreEnd = FixedStrike.Place(centre: strike.Centre(elapsedTicks: toElapsed), orientation: body.FixedOrientation, position: body.FixedPosition, reach: reach);
            var box = FixedAabb.Around(center: centreStart, radius: radius).Enclose(other: FixedAabb.Around(center: centreEnd, radius: radius));
            var hits = m_strikeHits.AsSpan(length: grid.Query(box: in box, destination: m_strikeHits), start: 0);

            // The grid answers cells in key order: the struck bodies are taken in index order.
            hits.Sort();
            foreach (var struck in hits) {
                if ((struck == striker) || body.Strike.HasMet(body: struck) || (m_entries[struck].Body is not { } target)) { continue; }

                var (startPosition, startOrientation) = StartPose(index: struck, body: target);

                if (!FixedStrikeContact.TryFirstContact(
                    centreEnd: centreEnd,
                    centreStart: centreStart,
                    endOrientation: target.FixedOrientation,
                    endPosition: target.FixedPosition,
                    meeting: out var meeting,
                    radius: radius,
                    startOrientation: startOrientation,
                    startPosition: startPosition,
                    volumes: target.ScaledColliderVolumes()
                )) {
                    continue;
                }

                var relative = ((centreEnd - centreStart) - (target.FixedPosition - startPosition));

                m_strikeWitnesses.Add(item: new WorldStrikeWitness(
                    Bearing: meeting.Bearing,
                    Fraction: meeting.Fraction,
                    Normal: meeting.Normal,
                    Point: meeting.Point,
                    RelativeVelocity: PerSecond(displacement: relative, stepTicks: stepTicks),
                    Strike: strike.Name,
                    Struck: struck,
                    Striker: striker,
                    Tick: tick
                ));
                body.NoteStrikeMet(body: struck);
                if (!body.Strike.CanMeet || (m_strikeWitnesses.Count >= WorldStrikes.MaximumPerTick)) { break; }
            }
        }
    }

    // A path sphere's radius carries the roundings of its middle and length.
    private static readonly FixedQ4816 PathSlack = FixedQ4816.FromRawBits(value: 4L);
    private static readonly FixedQ4816 Half = FixedQ4816.FromRawBits(value: (FixedQ4816.One.Value >> 1));

    // Where a body stood as the tick began: kept by BeginStrikes, or its pose now for a body that entered since.
    private (FixedVector3 Position, FixedQuaternion Orientation) StartPose(int index, WorldBody body) => ((m_strikeStarted[index] == m_strikeMark)
        ? (m_strikeStarts[index].Position, m_strikeStarts[index].Orientation)
        : (body.FixedPosition, body.FixedOrientation));
    // A displacement over a tick as a velocity, each lane's exact quotient truncated toward zero.
    private static FixedVector3 PerSecond(FixedVector3 displacement, ulong stepTicks) => new(
        X: Lane(raw: displacement.X.Value, stepTicks: stepTicks),
        Y: Lane(raw: displacement.Y.Value, stepTicks: stepTicks),
        Z: Lane(raw: displacement.Z.Value, stepTicks: stepTicks)
    );
    private static FixedQ4816 Lane(long raw, ulong stepTicks) =>
        FixedQ4816.FromRawBits(value: ((long)Int128.Clamp(value: ((((Int128)raw) * FixedTickConversion.TicksPerSecond) / stepTicks), min: long.MinValue, max: long.MaxValue)));
}
