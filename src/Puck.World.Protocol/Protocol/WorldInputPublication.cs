using Puck.Commands;

namespace Puck.World.Protocol;

/// <summary>A delivered record disclosed only to the input owner it names (<see cref="WorldOwnedRecords.ForOwner"/>).</summary>
public interface IWorldOwnedRecord {
    /// <summary>Gets the input owner the record belongs to.</summary>
    Principal Owner { get; }
}
/// <summary>Discloses a delivery's owner-scoped records to one recipient.</summary>
public static class WorldOwnedRecords {
    /// <summary>Returns the one record a recipient owns, without allocating on steady delivery.</summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="records">Every owner's records, at most one each.</param>
    /// <param name="owner">The recipient.</param>
    /// <param name="scratch">The recipient's reused one-element buffer, grown on first use.</param>
    /// <returns>The recipient's record, or empty when the delivery carries none for it.</returns>
    public static ReadOnlyMemory<T> ForOwner<T>(ReadOnlyMemory<T> records, Principal owner, ref T[] scratch) where T : struct, IWorldOwnedRecord {
        // By reference: a publication carries a whole baseline image, and the scan visits every owner's.
        foreach (ref readonly var record in records.Span) {
            if (record.Owner != owner) { continue; }
            if (scratch.Length == 0) { scratch = new T[1]; }
            scratch[0] = record;
            return scratch.AsMemory(length: 1, start: 0);
        }
        return ReadOnlyMemory<T>.Empty;
    }
}
/// <summary>One authoritative finite seat/session state cell.</summary>
public readonly record struct WorldInputSeatState(string Family, string State);
/// <summary>The authority's source decisions at an input epoch boundary, and what the owner's control applications
/// engage there, which a client playing the body from another machine binds its input by. Source memory is
/// immutable.</summary>
/// <param name="Owner">The input owner.</param>
/// <param name="Body">The 0-based index of the body the owner drives.</param>
/// <param name="Generation">The body slot's activation generation.</param>
/// <param name="Revision">The owner's source-profile revision.</param>
/// <param name="Epoch">The input epoch.</param>
/// <param name="Mapping">The admitted input tuple's id.</param>
/// <param name="Baseline">The channel image at the epoch boundary.</param>
/// <param name="Sources">The authority's decision for each source.</param>
/// <param name="Boundary">The switch that opened the epoch.</param>
/// <param name="SeatStates">The owner's authored seat-mode states.</param>
/// <param name="Engagement">The owner's engagement context state, one of <see cref="WorldContextFamilies"/>' engagement
/// states: the context group a client binds the owner's input in.</param>
/// <param name="DrivesDevice">Whether the owner drives a device (a screen's pad or a tabletop's rules), whose controls
/// a client submits as pressed rather than rotated into the world.</param>
/// <param name="Screen">The index of the screen the owner is captured on, or -1: the screen a client frames the owner's
/// view onto.</param>
/// <param name="Tabletop">The placement id of the tabletop the owner sits at, or <see langword="null"/>: the board a
/// client eases the owner's view down onto.</param>
/// <param name="TickSpace">The identity of the tick numbering the authority delivers in (its identity and delivery
/// timeline; <c>WorldServer.InputTickSpace</c>), nonzero. A remote seat names the one its input reconciled with on every
/// batch it stamps (<see cref="IntentSubmission.TickSpace"/>), so its authority knows a batch stamped against another
/// authority's ticks, or its own before a restore, for input of another owner's stream.</param>
public readonly record struct WorldInputPublication(Principal Owner, int Body, int Generation, uint Revision, ulong Epoch,
    ushort Mapping, PlayerIntent Baseline, ReadOnlyMemory<WorldInputSourceState> Sources, WorldInputSwitch Boundary,
    ReadOnlyMemory<WorldInputSeatState> SeatStates, string Engagement, bool DrivesDevice, int Screen, string? Tabletop, ulong TickSpace) : IWorldOwnedRecord;
/// <summary>The last input the authority answered for one owner, taken or refused: what tells a client that an input it
/// sent has had its answer, where an acknowledgement that a submission arrived does not. Disclosed only to its owner.</summary>
/// <param name="Owner">The input owner.</param>
/// <param name="Epoch">The input epoch of the batch answered.</param>
/// <param name="Sequence">The highest event sequence of the last batch with events the authority took or refused in that
/// epoch.</param>
/// <param name="Tick">The simulation tick that batch was answered in.</param>
/// <param name="Wait">The ticks that batch waited at the authority, from the tick it arrived for to <paramref name="Tick"/>:
/// a batch from another process stamped for a later tick than it arrived for waits for its stamp, and one that met a full
/// step waits for room. Zero for a batch answered on the tick it arrived for, and for one from this process. A client
/// reads the tick the batch arrived for (<paramref name="Tick"/> less this) to size how far ahead it stamps.</param>
public readonly record struct WorldInputAnswer(Principal Owner, ulong Epoch, uint Sequence, ulong Tick, ulong Wait) : IWorldOwnedRecord;
/// <summary>The exact continuation of the body an owner drives, as the authority held it after a tick: what a client
/// restores its prediction of its own body from before replaying the input the authority had not yet taken. Disclosed
/// only to its owner.</summary>
/// <param name="Owner">The input owner whose body it is.</param>
/// <param name="Tick">The simulation tick the continuation was captured after.</param>
/// <param name="EngineTick">The engine-tick boundary that tick completed at, where the body's next step starts.</param>
/// <param name="Body">The body's 0-based index at the authority.</param>
/// <param name="Generation">The body slot's activation generation.</param>
/// <param name="Entry">The body's continuation as the authority's codec carries it, opaque to this protocol: the whole
/// continuation in process and once a stream's receiver has rebuilt it, its stream payload (whole, or a difference from
/// the continuation the recipient holds) on the federation wire. The memory is immutable.</param>
public readonly record struct WorldOwnBody(Principal Owner, ulong Tick, ulong EngineTick, int Body, int Generation, ReadOnlyMemory<byte> Entry) : IWorldOwnedRecord;
