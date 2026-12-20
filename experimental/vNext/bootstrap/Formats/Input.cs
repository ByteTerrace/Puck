using System.Globalization;
using System.Text;

namespace Puck.Formats;

/// <summary>Which world a thing is of (spec/input.md §1): the federation it is played in, who made it (zero: nobody has a key yet), its family, and the 32 digits its maker drew.</summary>
public sealed record Identity(Digest Federation, Digest Maker, string Family, string Nonce) {
    public const int MostFamily = 64, Size = 32 + 32 + MostFamily + 16;

    public byte[] Encode() {
        var family = Encoding.UTF8.GetBytes(Family);
        Require.That(family.Length is >= 1 and <= MostFamily, "INP01", $"the family '{Family}' is not 1 to {MostFamily} bytes; name the world shorter");
        return new ByteWriter().D(Federation).D(Maker).Bytes(family).Zeros(MostFamily - family.Length).Bytes(Convert.FromHexString(Nonce)).ToArray();
    }

    public static Identity Read(ref ByteReader r) {
        var (federation, maker) = (r.D("federation"), r.D("maker"));
        return new(federation, maker, Encoding.UTF8.GetString(r.Bytes(MostFamily, "family")).TrimEnd('\0'), Convert.ToHexStringLower(r.Bytes(16, "nonce")));
    }

    /// <summary>The WorldId.</summary>
    public Digest World => Hash.Tagged("puck.world.v2", Encode());
}

public sealed record Route(ushort Port, Digest World);
public sealed record Command(ushort Seat, byte[] Bytes) {
    public bool Equals(Command? o) => o is not null && Seat == o.Seat && Bytes.AsSpan().SequenceEqual(o.Bytes);
    public override int GetHashCode() => Seat;
}
public sealed record Sample(ushort Port, Digest Sender, ulong SenderTick, byte[] Bytes) {
    public bool Equals(Sample? o) => o is not null && Port == o.Port && Sender == o.Sender && SenderTick == o.SenderTick && Bytes.AsSpan().SequenceEqual(o.Bytes);
    public override int GetHashCode() => Port;
}
public sealed record Event(ushort Port, Digest Sender, ulong Seq, byte[] Bytes) {
    public bool Equals(Event? o) => o is not null && Port == o.Port && Sender == o.Sender && Seq == o.Seq && Bytes.AsSpan().SequenceEqual(o.Bytes);
    public override int GetHashCode() => Port;
}
public sealed record Ack(ushort Port, ulong Floor);

/// <summary>Pre-tick event state. Floor is acked for outbound ports, NextSeq is unused for inbound.</summary>
public readonly record struct EventState(Digest Peer, ulong Floor, ulong NextSeq);

/// <summary>One world's input for one tick (spec/input.md §2).</summary>
public sealed record TickInput(ulong Tick, Digest? Switch, Seq<Route> Routes, Seq<Command> Commands, Seq<Sample> Samples, Seq<Event> Events, Seq<Ack> Acks) {
    public static TickInput Empty(ulong tick) => new(tick, null, Seq<Route>.Empty, Seq<Command>.Empty, Seq<Sample>.Empty, Seq<Event>.Empty, Seq<Ack>.Empty);

    public byte[] Encode() {
        var w = new ByteWriter().U64(Tick).U8(Switch is null ? 0 : 1);
        if (Switch is { } plan) {
            w.D(plan);
        }
        w.U16(Routes.Count);
        foreach (var r in Routes) {
            w.U16(r.Port).D(r.World);
        }
        w.U16(Commands.Count);
        foreach (var c in Commands) {
            w.U16(c.Seat).U16(c.Bytes.Length).Bytes(c.Bytes);
        }
        w.U16(Samples.Count);
        foreach (var s in Samples) {
            w.U16(s.Port).D(s.Sender).U64(s.SenderTick).U32(s.Bytes.Length).Bytes(s.Bytes);
        }
        w.U16(Events.Count);
        foreach (var e in Events) {
            w.U16(e.Port).D(e.Sender).U64(e.Seq).U32(e.Bytes.Length).Bytes(e.Bytes);
        }
        w.U16(Acks.Count);
        foreach (var a in Acks) {
            w.U16(a.Port).U64(a.Floor);
        }
        return w.ToArray();
    }

    /// <summary>Reads a TickInput, checking its own canonical form (INP01-INP03, INP05, INP10).</summary>
    public static TickInput Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "INP01", "TickInput");
        var input = Read(ref r);
        if (r.Remaining > 0) {
            throw new Refusal("INP10", $"TickInput has {r.Remaining} bytes after its end; nothing follows the acknowledgements");
        }
        return input.Canonical();
    }

    /// <summary>Reads one record's fields and leaves the reader at its end; <see cref="Canonical"/> checks them.</summary>
    internal static TickInput Read(ref ByteReader r) {
        var tick = r.U64("tick");
        var flags = r.U8("flags");
        Require.That(flags <= 1, "INP02", $"TickInput flags are {flags}; only bit 0 (switch) is defined, so clear the others");
        Digest? sw = flags == 1 ? r.D("switch plan") : null;
        var routes = new List<Route>();
        for (int i = 0, n = r.U16("route count"); i < n; i++) {
            routes.Add(new Route(r.U16("route port"), r.D("route world")));
        }
        var commands = new List<Command>();
        for (int i = 0, n = r.U16("command count"); i < n; i++) {
            var seat = r.U16("command seat");
            var len = r.U16("command length");
            commands.Add(new Command(seat, r.Bytes(len, "command bytes").ToArray()));
        }
        var samples = new List<Sample>();
        for (int i = 0, n = r.U16("sample count"); i < n; i++) {
            var port = r.U16("sample port");
            var sender = r.D("sample sender");
            var st = r.U64("sample sender tick");
            var len = (int)Math.Min(r.U32("sample length"), int.MaxValue);
            samples.Add(new Sample(port, sender, st, r.Bytes(len, "sample bytes").ToArray()));
        }
        var events = new List<Event>();
        for (int i = 0, n = r.U16("event count"); i < n; i++) {
            var port = r.U16("event port");
            var sender = r.D("event sender");
            var seq = r.U64("event seq");
            var len = (int)Math.Min(r.U32("event length"), int.MaxValue);
            events.Add(new Event(port, sender, seq, r.Bytes(len, "event bytes").ToArray()));
        }
        var acks = new List<Ack>();
        for (int i = 0, n = r.U16("ack count"); i < n; i++) {
            acks.Add(new Ack(r.U16("ack port"), r.U64("ack floor")));
        }
        return new TickInput(tick, sw, routes.ToArray(), commands.ToArray(), samples.ToArray(), events.ToArray(), acks.ToArray());
    }

    /// <summary>This record, refused unless its lists are sorted and unique and no command is the absent one.</summary>
    internal TickInput Canonical() {
        Increasing("routes", Routes.Select(x => (ulong)x.Port), "port");
        Increasing("commands", Commands.Select(x => (ulong)x.Seat), "seat");
        Increasing("samples", Samples.Select(x => (ulong)x.Port), "port");
        Increasing("acks", Acks.Select(x => (ulong)x.Port), "port");
        for (var i = 1; i < Events.Count; i++) {
            var ok = Events[i].Port > Events[i - 1].Port || (Events[i].Port == Events[i - 1].Port && Events[i].Seq > Events[i - 1].Seq);
            Require.That(ok, "INP03", $"events is not sorted or has a duplicate (port, seq) ({Events[i].Port}, {Events[i].Seq}); the authority must sort and deduplicate before sealing");
        }
        foreach (var c in Commands) {
            Require.That(c.Bytes.AsSpan().IndexOfAnyExcept((byte)0) >= 0, "INP05", $"seat {c.Seat}'s command is all zero bytes, which is the absent command; omit it");
        }
        return this;
    }

    /// <summary>Recorded bytes are values of their type (INP14): no snorm16 -32768, no bool 2, zero padding.</summary>
    static void Value(LayoutDescriptor layout, byte[] bytes, string what) {
        try {
            Restore.Check(layout, bytes);
        } catch (Refusal r) when (r.At is { } at) {
            throw new Refusal("INP14", $"{what} is not a value of its type ({(r.Path is { } path ? $"field '{path}', " : "")}offset {at.Offset}: {at.Reason}); quantize it to the type (an axis to [-32767, 32767]) before recording it");
        }
    }

    static void Increasing(string list, IEnumerable<ulong> keys, string key) {
        ulong? prev = null;
        foreach (var k in keys) {
            Require.That(prev is null || k > prev, "INP03", $"{list} is not sorted or has a duplicate {key} {k}; the authority must sort and deduplicate before sealing");
            prev = k;
        }
    }

    /// <summary>
    /// Checks the input against the plan tick t runs under and the world block's port state before the tick
    /// (INP04, INP06-INP09, INP14-INP16). Supply pre-route state for every event port the input touches.
    /// Without portState only plan and value checks run.
    /// </summary>
    public void Check(Plan plan, Func<Digest, LayoutDescriptor> layouts, Func<ushort, EventState>? portState = null) {
        var changes = new Dictionary<ushort, EventState>();
        foreach (var rt in Routes) {
            var ok = rt.Port < plan.Ports.Count && plan.Ports[rt.Port].Kind is PortKind.EventIn or PortKind.EventOut;
            Require.That(ok, "INP06", $"a route names port {rt.Port}, which is not an event port of the plan; record it against the right port");
            if (portState is null) continue;
            var before = portState(rt.Port);
            if (before.Peer == rt.World) continue;
            var outbound = plan.Ports[rt.Port].Kind == PortKind.EventOut;
            if (outbound) {
                var pending = before.NextSeq - 1 - before.Floor;
                Require.That(pending == 0, "INP15", $"port {rt.Port} changes destination with {pending} events pending; wait for their acknowledgement before re-routing");
            }
            changes[rt.Port] = new EventState(rt.World, 0, outbound ? 1UL : 0);
        }
        EventState? State(ushort port) => changes.TryGetValue(port, out var value) ? value : portState?.Invoke(port);
        foreach (var c in Commands) {
            Require.That(c.Seat < plan.Seats.Count, "INP06", $"a command names port {c.Seat}, which is not a seat port of the plan; record it against the right port");
            var layout = layouts(plan.Seats[c.Seat].Layout);
            var size = layout.Size;
            Require.That(c.Bytes.Length == size, "INP04", $"seat {c.Seat} has {c.Bytes.Length} command bytes but its layout is {size}; quantize the command to the seat's type");
            Value(layout, c.Bytes, $"seat {c.Seat}'s command");
        }
        Port PortOf(ushort port, PortKind kind, string what) {
            var ok = port < plan.Ports.Count && plan.Ports[port].Kind == kind;
            Require.That(ok, "INP06", $"{what} names port {port}, which is not a {kind} port of the plan; record it against the right port");
            return plan.Ports[port];
        }
        foreach (var s in Samples) {
            var p = PortOf(s.Port, PortKind.SampledIn, "a sample");
            Require.That(s.Bytes.Length == p.MaxBytes, "INP07", $"port {s.Port}'s sample has {s.Bytes.Length} bytes but its record is {p.MaxBytes}; record the whole export record");
            Value(layouts(p.Layout), s.Bytes, $"port {s.Port}'s sample");
        }
        foreach (var group in Events.GroupBy(e => e.Port)) {
            var p = PortOf(group.Key, PortKind.EventIn, "an event");
            var state = State(group.Key);
            var floor = state?.Floor;
            var k = 0;
            foreach (var e in group) {
                k++;
                if (state is { } inbound)
                    Require.That(!inbound.Peer.IsZero && e.Sender == inbound.Peer, "INP16",
                        $"port {e.Port}'s event comes from {e.Sender}, not its source {inbound.Peer}; record events from the port's source only");
                var ok = e.Seq != 0 && (floor is null || (e.Seq > floor && e.Seq - floor == (ulong)k))
                    && k <= p.Capacity && e.Bytes.Length <= p.MaxBytes;
                Require.That(ok, "INP08", $"port {e.Port}'s event seq {e.Seq} does not follow {floor}, or exceeds the capacity {p.Capacity}, or has {e.Bytes.Length} bytes over {p.MaxBytes}; record only the next events, in order");
                Value(layouts(p.Layout), e.Bytes, $"port {e.Port}'s event {e.Seq}");
            }
        }
        foreach (var a in Acks) {
            PortOf(a.Port, PortKind.EventOut, "an acknowledgement");
            if (State(a.Port) is (_, var acked, var next)) {
                Require.That(a.Floor > acked && a.Floor < next, "INP09", $"port {a.Port}'s acknowledgement {a.Floor} is not above {acked} and below {next}; record only new floors");
            }
        }
    }
}

/// <summary>
/// A recording (spec/input.md §2): the identity of the world it was made in, then each tick's commands as a canonical TickInput, from
/// tick 1 without a gap.
/// </summary>
public sealed record Recording(Identity Of, Seq<TickInput> Inputs) {
    public static byte[] Tag => Hash.Tag("puck.recording.v2");

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Tag).Bytes(Of.Encode());
        foreach (var i in Inputs) {
            w.Bytes(i.Encode());
        }
        return w.ToArray();
    }

    public static Recording Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "INP01", "recording");
        Require.That(r.Bytes(Tag.Length, "tag").SequenceEqual(Tag), "INP01", "a recording starts with its tag, puck.recording.v2; fetch it again by hash");
        var of = Identity.Read(ref r);
        var inputs = new List<TickInput>();
        while (r.Remaining > 0) {
            var i = TickInput.Read(ref r).Canonical();
            Require.That(i.Tick == (ulong)inputs.Count + 1, "INP11", $"the stream's tick {i.Tick} does not follow {inputs.Count}; ticks are consecutive from 1");
            var other = i.Switch is not null ? "a switch" : i.Routes.Count > 0 ? "a route" : i.Samples.Count > 0 ? "a sample" : i.Events.Count > 0 ? "an event" : i.Acks.Count > 0 ? "an acknowledgement" : null;
            Require.That(other is null, "INP21", $"the recording's tick {i.Tick} holds {other}; a recording holds commands only, so record the seats and let the authority seal the rest");
            inputs.Add(i);
        }
        return new Recording(of, inputs.ToArray());
    }
}

/// <summary>The chain (spec/input.md §3).</summary>
public static class Chain {
    public static Digest Genesis(Digest world, Digest plan) =>
        Hash.Tagged("puck.chain.genesis.v1", new ByteWriter().D(world).D(plan).ToArray());

    /// <summary>Extend a verified chain with canonical TickInput bytes. Pass the expected successor tick.</summary>
    public static Digest Next(Digest previous, Digest world, uint epoch, ulong tick, Digest plan, ReadOnlySpan<byte> input) {
        var reader = new ByteReader(input, "INP01", "TickInput");
        var actual = reader.U64("tick");
        Require.That(tick != 0 && actual == tick, "INP11",
            $"the stream's tick {actual} does not follow {(tick == 0 ? ulong.MaxValue : tick - 1)}; ticks are consecutive from 1");
        return Hash.Tagged("puck.chain.v1", new ByteWriter().D(previous).D(world).U32(epoch).U64(tick).D(plan).U32(input.Length).Bytes(input).ToArray());
    }
}

/// <summary>spec/input.md §4 and §6. The scheme stays on the wire for key rotation.</summary>
public sealed record TaggedSignature(string Scheme, byte[] Bytes) {
    public void Write(ByteWriter w) => w.Str(Scheme).U32((uint)Bytes.Length).Bytes(Bytes);

    public static TaggedSignature Read(ref ByteReader r, string record) {
        var scheme = r.Str("signature scheme", "INP01");
        var n = r.U32("signature length");
        var bytes = r.Bytes((int)Math.Min(n, int.MaxValue), "signature");
        Require.That(scheme == P384Signature.Scheme && n == P384Signature.Size, "INP17",
            $"the {record}'s signature must be {P384Signature.Scheme} with 96 bytes");
        P384Signature.CheckInput(bytes);
        return new TaggedSignature(scheme, bytes.ToArray());
    }
}

/// <summary>The lease's signing input and record (spec/input.md §4), signed by its signer's key: the owner's root or a node's.</summary>
public sealed record Lease(Digest World, uint Epoch, Digest Holder, ulong FromTick, Digest Checkpoint, Digest Previous) {
    public byte[] Body() => new ByteWriter().Bytes(Hash.Tag("puck.lease.v1")).D(World).U32(Epoch).D(Holder).U64(FromTick).D(Checkpoint).D(Previous).ToArray();
    public byte[] Signed(Digest signer, TaggedSignature signature) {
        var w = new ByteWriter().Bytes(Body()).D(signer);
        signature.Write(w);
        return w.ToArray();
    }

    public static int BodySize => Hash.Tag("puck.lease.v1").Length + 32 + 4 + 32 + 8 + 32 + 32;

    /// <summary>Reads a lease body: the signing input.</summary>
    public static Lease DecodeBody(ReadOnlySpan<byte> bytes) {
        var tag = Hash.Tag("puck.lease.v1");
        Require.That(bytes.Length == BodySize && bytes[..tag.Length].SequenceEqual(tag), "INP01", $"a lease body is {BodySize} bytes starting with its tag, not {bytes.Length}; the record is truncated: fetch it again");
        var r = new ByteReader(bytes, "INP01", "lease") { Position = tag.Length };
        return new Lease(r.D("world"), r.U32("epoch"), r.D("holder"), r.U64("from tick"), r.D("checkpoint"), r.D("previous lease"));
    }

    public static (Lease Lease, Digest Signer, TaggedSignature Signature) Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "INP01", "lease");
        var lease = DecodeBody(r.Bytes(BodySize, "body"));
        var signer = r.D("signer");
        var signature = TaggedSignature.Read(ref r, "lease");
        r.End("INP10");
        return (lease, signer, signature);
    }
}

/// <summary>A checkpoint (spec/input.md §4): a product.</summary>
public sealed record Checkpoint(Identity Of, uint Epoch, ulong Tick, Digest Chain, Digest Plan, Fingerprint State, Digest Snapshot) {
    static byte[] Tag => [.. Hash.Tag("puck.checkpoint.v3"), 0];
    public static int Size => Tag.Length + 4 + 8 + Identity.Size + 32 + 32 + Fingerprint.Size + 32;
    public byte[] Encode() => new ByteWriter().Bytes(Tag).U32(Epoch).U64(Tick).Bytes(Of.Encode()).D(Chain).D(Plan).F(State).D(Snapshot).ToArray();

    public static Checkpoint Decode(ReadOnlySpan<byte> bytes) {
        Require.That(bytes.Length == Size && bytes[..Tag.Length].SequenceEqual(Tag), "INP01",
            $"a checkpoint is {Size} bytes starting with its tag, puck.checkpoint.v3, not {bytes.Length}; the record is truncated or another version's: fetch it again");
        var r = new ByteReader(bytes, "INP01", "checkpoint") { Position = Tag.Length };
        var (epoch, tick) = (r.U32("epoch"), r.U64("tick"));
        return new Checkpoint(Identity.Read(ref r), epoch, tick, r.D("chain"), r.D("plan"), r.F("state"), r.D("snapshot"));
    }
}

/// <summary>The snapshot of a checkpoint made as its world plays: a header of the world and the tick, then the arena, so that no other save has its name (spec/input.md §4).</summary>
public static class PlaySnapshot {
    static byte[] Tag => Hash.Tag("puck.save.v1");
    public static int HeaderSize => Tag.Length + 32 + 8;
    public static byte[] Encode(Digest world, ulong tick, ReadOnlySpan<byte> arena) => new ByteWriter().Bytes(Tag).D(world).U64(tick).Bytes(arena).ToArray();

    /// <summary>The arena in a checkpoint's snapshot, whether it was made in play or at a quit.</summary>
    public static ReadOnlySpan<byte> Arena(Checkpoint c, ReadOnlySpan<byte> snapshot) =>
        snapshot.Length > HeaderSize && snapshot[..HeaderSize].SequenceEqual(Encode(c.Of.World, c.Tick, [])) ? snapshot[HeaderSize..] : snapshot;
}

/// <summary>A prepare acknowledgement's signing input (spec/input.md §6).</summary>
public sealed record Prepare(Digest World, uint Epoch, Digest Node, Digest Predecessor, Digest Candidate, uint Status, string Reason) {
    public const uint Ready = 1, Refused = 2;
    public byte[] Body() => new ByteWriter().Bytes(Hash.Tag("puck.prepare.v1")).D(World).U32(Epoch).D(Node).D(Predecessor).D(Candidate).U32(Status).Str(Reason).ToArray();

    /// <summary>Reads a prepare body: the signing input.</summary>
    public static Prepare DecodeBody(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "INP01", "prepare");
        var p = ReadBody(ref r);
        r.End("INP10");
        return p;
    }

    public byte[] Signed(TaggedSignature signature) {
        var w = new ByteWriter().Bytes(Body());
        signature.Write(w);
        return w.ToArray();
    }

    public static (Prepare Prepare, TaggedSignature Signature) Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "INP01", "prepare");
        var p = ReadBody(ref r);
        var signature = TaggedSignature.Read(ref r, "prepare");
        r.End("INP10");
        return (p, signature);
    }

    static Prepare ReadBody(ref ByteReader r) {
        var tag = Hash.Tag("puck.prepare.v1");
        Require.That(r.Bytes(tag.Length, "tag").SequenceEqual(tag), "INP01", "a prepare body starts with its tag; fetch the prepare again");
        var p = new Prepare(r.D("world"), r.U32("epoch"), r.D("node"), r.D("predecessor"), r.D("candidate"), r.U32("status"), r.Str("reason", "INP01"));
        Require.That(p.Status is Ready or Refused && (p.Status == Ready) == (p.Reason.Length == 0), "INP13", $"prepare status {p.Status} must be 1 (ready, with no reason) or 2 (refused, with a reason); write the prepare as spec/input.md §6 does");
        return p;
    }
}

/// <summary>The per-release report (spec/input.md §6), text, signed by the node's P-384 key.</summary>
public sealed record Report(Digest World, Digest Node, uint Epoch, Digest Release, Digest Plan, bool Accepted, ulong? Tick, string Reason) {
    public string SigningInput() {
        Require.That(Accepted ? Tick.HasValue && Reason.Length == 0
            : Reason.Length > 0 && Reason.All(c => c is >= ' ' and <= '~'), "INP12",
            "report line 7 must give an accepted tick or a refusal with one printable ASCII reason; write the report as spec/input.md §6 does");
        var outcome = Accepted ? $"accepted {Tick}" : $"refused {(Tick is { } t ? t.ToString(CultureInfo.InvariantCulture) : "prepare")} {Reason}";
        return $"puck-report 1\nworld {World}\nnode {Node}\nepoch {Epoch}\nrelease {Release}\nplan {Plan}\noutcome {outcome}\n";
    }

    /// <summary>The report with its signature line.</summary>
    public string Text(ReadOnlySpan<byte> signature) => SigningInput() + $"signature {P384Signature.Scheme} {Convert.ToHexStringLower(signature)}\n";

    public static (Report Report, byte[] Signature) Decode(ReadOnlySpan<byte> bytes) {
        Require.That(!bytes.ContainsAnyInRange((byte)128, byte.MaxValue), "INP12",
            "report contains non-ASCII bytes; write the report as spec/input.md §6 does");
        return Decode(Encoding.ASCII.GetString(bytes));
    }

    /// <summary>Reads a report (the signing input, then 'signature ecdsa-p384-sha384' and its hex), giving the report and the signature.</summary>
    public static (Report Report, byte[] Signature) Decode(string text) {
        int at = text.LastIndexOf("\nsignature ", StringComparison.Ordinal) + 1;
        Require.That(at > 0 && text.EndsWith('\n'), "INP12", "report line 8 must give the signature and end with LF");
        var report = ParseBody(text[..at]);
        var sig = text[(at + "signature ".Length)..^1].Split(' ');
        Require.That(sig.Length == 2 && sig[0] == P384Signature.Scheme && sig[1].Length == 2 * P384Signature.Size && Hex.IsLower(sig[1]), "INP17",
            $"the report's signature must be {P384Signature.Scheme} with 96 bytes");
        var signature = Convert.FromHexString(sig[1]);
        P384Signature.CheckInput(signature);
        return (report, signature);
    }

    public static Report ParseBody(string text) {
        var lines = text.Split('\n');
        Require.That(lines.Length == 8 && lines[^1] == "", "INP12", "the report body must have seven LF-terminated lines");
        string Line(int n, string key) {
            var l = lines[n];
            Require.That(l.StartsWith(key + " ", StringComparison.Ordinal), "INP12", $"report line {n + 1} is '{l}' but must be '{key} ...'; write the report as spec/input.md §6 does");
            return l[(key.Length + 1)..];
        }
        Require.That(lines[0] == "puck-report 1", "INP12", $"report line 1 is '{lines[0]}' but must be 'puck-report 1'; write the report as spec/input.md §6 does");
        var world = Digest.Parse(Line(1, "world"), "INP12", "world");
        var node = Digest.Parse(Line(2, "node"), "INP12", "node");
        var epoch = Decimal(Line(3, "epoch"), 4);
        var release = Digest.Parse(Line(4, "release"), "INP12", "release");
        var plan = Digest.Parse(Line(5, "plan"), "INP12", "plan");
        var outcome = Line(6, "outcome");
        Report report;
        if (outcome.StartsWith("accepted ", StringComparison.Ordinal)) {
            report = new Report(world, node, (uint)epoch, release, plan, true, Decimal(outcome[9..], 7), "");
        } else {
            Require.That(outcome.StartsWith("refused ", StringComparison.Ordinal), "INP12", $"report line 7 is 'outcome {outcome}' but must be 'outcome accepted <tick>' or 'outcome refused <tick|prepare> <reason>'; write the report as spec/input.md §6 does");
            var rest = outcome[8..];
            var space = rest.IndexOf(' ');
            Require.That(space > 0 && space < rest.Length - 1, "INP12", $"report line 7 is 'outcome {outcome}' but a refusal needs a tick or 'prepare' and a reason; write the report as spec/input.md §6 does");
            var when = rest[..space];
            report = new Report(world, node, (uint)epoch, release, plan, false, when == "prepare" ? null : Decimal(when, 7), rest[(space + 1)..]);
        }
        Require.That(report.SigningInput() == text, "INP12", "report line 1 is not canonical; write the report as spec/input.md §6 does");
        return report;
    }

    static ulong Decimal(string s, int line) {
        var ok = s.Length > 0 && s.All(char.IsAsciiDigit) && (s == "0" || s[0] != '0') && ulong.TryParse(s, CultureInfo.InvariantCulture, out _);
        Require.That(ok, "INP12", $"report line {line} holds '{s}', not a decimal without leading zeros; write the report as spec/input.md §6 does");
        return ulong.Parse(s, CultureInfo.InvariantCulture);
    }

    public static string Utf8(byte[] b) => Encoding.UTF8.GetString(b);
}
