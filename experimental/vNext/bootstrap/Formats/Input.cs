using System.Globalization;
using System.Text;

namespace Puck.Formats;

/// <summary>Identifies a world by federation, the id of the world whose question started it (zero if it runs by itself), family name, and 16-byte nonce (32 lowercase hex digits).</summary>
public sealed record Identity(Digest Federation, Digest Maker, string Family, string Nonce) {
    public const int MostFamily = 64, Size = 32 + 32 + MostFamily + 16;
    public bool Started => !Maker.IsZero;

    public byte[] Encode() {
        var family = Encoding.UTF8.GetBytes(Family);
        Require.That(family.Length is >= 1 and <= MostFamily, "INP01", $"World family `{Family}` is {family.Length} {(family.Length == 1 ? "byte" : "bytes")}; expected 1..={MostFamily} UTF-8 bytes");
        return new ByteWriter().D(Federation).D(Maker).Bytes(family).Zeros(MostFamily - family.Length).Bytes(Convert.FromHexString(Nonce)).ToArray();
    }

    public static Identity Read(ref ByteReader r) {
        var (federation, maker) = (r.D("federation"), r.D("maker"));
        return new(federation, maker, Encoding.UTF8.GetString(r.Bytes(MostFamily, "family")).TrimEnd('\0'), Convert.ToHexStringLower(r.Bytes(16, "nonce")));
    }

    /// <summary>Gets the domain-separated SHA-256 <c>WorldId</c>.</summary>
    public Digest World => Hash.Tagged("puck.world.v2", Encode());
}

/// <summary>Binds a port or an ask to the world at its other end, or to none if zero. Asks count on after the ports.</summary>
public sealed record Route(ushort Port, Digest World);
public sealed record Command(ushort Seat, byte[] Bytes) {
    public bool Equals(Command? o) => o is not null && Seat == o.Seat && Bytes.AsSpan().SequenceEqual(o.Bytes);
    public override int GetHashCode() => Seat;
}
/// <summary>The value that the port's world exported at its tick <paramref name="SenderTick"/>.</summary>
public sealed record Sample(ushort Port, ulong SenderTick, byte[] Bytes) {
    public bool Equals(Sample? o) => o is not null && Port == o.Port && SenderTick == o.SenderTick && Bytes.AsSpan().SequenceEqual(o.Bytes);
    public override int GetHashCode() => Port;
}
/// <summary>Gives a free row of the function with index <paramref name="Answer"/> to a place of another world's port. Its index is the <paramref name="Asker"/> from then on.</summary>
public sealed record Joined(ushort Answer, uint Asker, Digest World, uint Place);
/// <summary>A question that <paramref name="Asker"/> asks of the function with index <paramref name="Answer"/>, by its number in the asking world.</summary>
public sealed record Question(ushort Answer, uint Asker, ulong Number, byte[] Bytes) {
    public bool Equals(Question? o) => o is not null && Answer == o.Answer && Asker == o.Asker && Number == o.Number && Bytes.AsSpan().SequenceEqual(o.Bytes);
    public override int GetHashCode() => Answer;
}
/// <summary>The answer to question <paramref name="Number"/> from a place of the ask with index <paramref name="Ask"/>.</summary>
public sealed record Reply(ushort Ask, uint Place, ulong Number, byte[] Bytes) {
    public bool Equals(Reply? o) => o is not null && Ask == o.Ask && Place == o.Place && Number == o.Number && Bytes.AsSpan().SequenceEqual(o.Bytes);
    public override int GetHashCode() => Ask;
}

/// <summary>Represents all sealed inputs delivered to one world for one simulation tick.</summary>
public sealed record TickInput(ulong Tick, Digest? Switch, Seq<Route> Routes, Seq<Command> Commands, Seq<Sample> Samples, Seq<Joined> Joins, Seq<Question> Questions, Seq<Reply> Replies) {
    /// <summary>Whether this tick failed when it was recorded. Then it is the last one of its recording, and never part of a chain.</summary>
    public bool Failed { get; init; }

    const int Switches = 1, Fails = 2;

    public static TickInput Empty(ulong tick) => new(tick, null, Seq<Route>.Empty, Seq<Command>.Empty, Seq<Sample>.Empty, Seq<Joined>.Empty, Seq<Question>.Empty, Seq<Reply>.Empty);

    public byte[] Encode() {
        var w = new ByteWriter().U64(Tick).U8((Switch is null ? 0 : Switches) | (Failed ? Fails : 0));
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
            w.U16(s.Port).U64(s.SenderTick).U32(s.Bytes.Length).Bytes(s.Bytes);
        }
        w.U16(Joins.Count);
        foreach (var j in Joins) {
            w.U16(j.Answer).U32(j.Asker).D(j.World).U32(j.Place);
        }
        w.U16(Questions.Count);
        foreach (var q in Questions) {
            w.U16(q.Answer).U32(q.Asker).U64(q.Number).U32(q.Bytes.Length).Bytes(q.Bytes);
        }
        w.U16(Replies.Count);
        foreach (var a in Replies) {
            w.U16(a.Ask).U32(a.Place).U64(a.Number).U32(a.Bytes.Length).Bytes(a.Bytes);
        }
        return w.ToArray();
    }

    /// <summary>Decodes a <see cref="TickInput"/> and validates its canonical encoding (<c>INP01</c>–<c>INP03</c>, <c>INP05</c>, <c>INP10</c>).</summary>
    public static TickInput Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "INP01", "TickInput");
        var input = Read(ref r);
        if (r.Remaining > 0) {
            throw new Refusal("INP10", $"Unexpected trailing data in TickInput: {r.Remaining} {(r.Remaining == 1 ? "byte remains" : "bytes remain")} after the answers. Remove the trailing {(r.Remaining == 1 ? "byte" : "bytes")}.");
        }
        Require.That(!input.Failed, "INP02", "TickInput says that its tick failed. Only the last tick of a recording can say so.");
        return input.Canonical();
    }

    /// <summary>Reads one record, checking lengths and flags. Call <see cref="Canonical"/> to check ordering and command presence.</summary>
    internal static TickInput Read(ref ByteReader r) {
        var tick = r.U64("tick");
        var flags = r.U8("flags");
        Require.That(flags <= (Switches | Fails), "INP02", $"TickInput flags value is {flags}; only bit 0 (switch) and bit 1 (failed) are defined. Clear reserved bits.");
        Digest? sw = (flags & Switches) != 0 ? r.D("switch plan") : null;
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
            var st = r.U64("sample sender tick");
            var len = (int)Math.Min(r.U32("sample length"), int.MaxValue);
            samples.Add(new Sample(port, st, r.Bytes(len, "sample bytes").ToArray()));
        }
        var joins = new List<Joined>();
        for (int i = 0, n = r.U16("joined count"); i < n; i++) {
            joins.Add(new Joined(r.U16("joined function"), r.U32("joined asker"), r.D("asking world"), r.U32("asking place")));
        }
        var questions = new List<Question>();
        for (int i = 0, n = r.U16("question count"); i < n; i++) {
            var (answer, asker, number) = (r.U16("question function"), r.U32("asker"), r.U64("question number"));
            questions.Add(new Question(answer, asker, number, r.Bytes((int)Math.Min(r.U32("question length"), int.MaxValue), "question bytes").ToArray()));
        }
        var replies = new List<Reply>();
        for (int i = 0, n = r.U16("answer count"); i < n; i++) {
            var (ask, place, number) = (r.U16("answer ask"), r.U32("answer place"), r.U64("answer number"));
            replies.Add(new Reply(ask, place, number, r.Bytes((int)Math.Min(r.U32("answer length"), int.MaxValue), "answer bytes").ToArray()));
        }
        return new TickInput(tick, sw, routes.ToArray(), commands.ToArray(), samples.ToArray(), joins.ToArray(), questions.ToArray(), replies.ToArray()) { Failed = (flags & Fails) != 0 };
    }

    /// <summary>Validates that all lists are strictly sorted and no command consists solely of zero bytes.</summary>
    internal TickInput Canonical() {
        Increasing("routes", Routes.Select(x => (ulong)x.Port), "port");
        Increasing("commands", Commands.Select(x => (ulong)x.Seat), "seat");
        Increasing("samples", Samples.Select(x => (ulong)x.Port), "port");
        Increasing("joined", Joins.Select(x => (ulong)x.Answer << 32 | x.Asker), "asker");
        Increasing("answers", Replies.Select(x => (ulong)x.Ask << 32 | x.Place), "place");
        // Questions stand in the order of their decision, which the deciding world's authority chooses.
        var asking = new HashSet<(ushort, uint)>();
        foreach (var q in Questions) {
            Require.That(asking.Add((q.Answer, q.Asker)), "INP03", $"TickInput has two questions of asker {q.Asker} for function {q.Answer}. An asker has one open question.");
        }
        foreach (var c in Commands) {
            Require.That(c.Bytes.AsSpan().IndexOfAnyExcept((byte)0) >= 0, "INP05", $"Command for seat `{c.Seat}` has no nonzero bytes. Omit absent commands.");
        }
        return this;
    }

    /// <summary>Validates recorded payload bytes against <paramref name="layout"/> (rejecting invalid <c>snorm16</c>, <c>bool</c>, or non-zero padding with <c>INP14</c>).</summary>
    static void Value(LayoutDescriptor layout, byte[] bytes, string what) {
        try {
            Restore.Check(layout, bytes);
        } catch (Refusal r) when (r.At is { } at) {
            throw new Refusal("INP14", $"Invalid value for {what} ({(r.Path is { } path ? $"field `{path}`, " : "")}offset {at.Offset}: {at.Reason}). Encode the input according to its layout.");
        }
    }

    static void Increasing(string list, IEnumerable<ulong> keys, string key) {
        ulong? prev = null;
        foreach (var k in keys) {
            Require.That(prev is null || k > prev, "INP03", $"TickInput {list} list is unsorted or duplicates {key} {k}. Sort and deduplicate before sealing.");
            prev = k;
        }
    }

    /// <summary>Validates this input's indices, sizes and values against <paramref name="plan"/> (<c>INP04</c>, <c>INP06</c>, <c>INP07</c>, <c>INP14</c>).</summary>
    public void Check(Plan plan, Func<Digest, LayoutDescriptor> layouts) {
        static string Bytes(int n) => $"{n} {(n == 1 ? "byte" : "bytes")}";
        T Of<T>(Seq<T> list, ushort index, string what) => index < list.Count ? list[index]
            : throw new Refusal("INP06", $"TickInput names {what} {index}, but the plan has {list.Count}. Use an index of the plan.");
        void Sized(int length, Digest layout, string what, string code) => Require.That(length == layouts(layout).Size, code, $"{what} is {Bytes(length)}, expected {Bytes(layouts(layout).Size)}. Encode the whole record by its layout.");
        foreach (var rt in Routes) {
            if (rt.Port >= plan.Ports.Count) Of(plan.Asks, (ushort)(rt.Port - plan.Ports.Count), "ask");
        }
        foreach (var c in Commands) {
            var seat = Of(plan.Seats, c.Seat, "seat");
            Sized(c.Bytes.Length, seat.Layout, $"Command for seat {c.Seat}", "INP04");
            Value(layouts(seat.Layout), c.Bytes, $"seat {c.Seat}'s command");
        }
        foreach (var s in Samples) {
            var port = Of(plan.Ports, s.Port, "port");
            Sized(s.Bytes.Length, port.Layout, $"Sample on port {s.Port}", "INP07");
            Value(layouts(port.Layout), s.Bytes, $"port {s.Port}'s sample");
        }
        void Some(Digest layout, byte[] bytes, string what) {
            Value(layouts(layout), bytes, what);
            Require.That(bytes.Length == 0 || bytes[0] == 1, "INP14", $"Invalid value for {what}: it is `none`. Leave out a question or an answer that is not there.");
        }
        void Among(uint index, uint count, string what) => Require.That(index < count, "INP06", $"TickInput names {what} {index}, but the plan has {count}. Use an index of the plan.");
        foreach (var j in Joins) Among(j.Asker, Of(plan.Answers, j.Answer, "function").Askers, "asker");
        foreach (var q in Questions) {
            var answer = Of(plan.Answers, q.Answer, "function");
            Among(q.Asker, answer.Askers, "asker");
            Sized(q.Bytes.Length, answer.Question, $"Question {q.Number} for function {q.Answer}", "INP07");
            Some(answer.Question, q.Bytes, $"question {q.Number} for function {q.Answer}");
        }
        foreach (var a in Replies) {
            var ask = Of(plan.Asks, a.Ask, "ask");
            Among(a.Place, ask.Places, "place");
            Sized(a.Bytes.Length, ask.Answer, $"Answer {a.Number} to ask {a.Ask}", "INP07");
            Some(ask.Answer, a.Bytes, $"answer {a.Number} to ask {a.Ask}");
        }
    }
}

/// <summary>
/// Records a world's identity and all that reached it, a canonical <see cref="TickInput"/> per tick from tick 1 without gaps. Switches are sealed apart.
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
        Require.That(r.Bytes(Tag.Length, "tag").SequenceEqual(Tag), "INP01", "Recording header tag is not `puck.recording.v2`. Fetch the recording again by content digest.");
        var of = Identity.Read(ref r);
        var inputs = new List<TickInput>();
        while (r.Remaining > 0) {
            var i = TickInput.Read(ref r).Canonical();
            Require.That(i.Tick == (ulong)inputs.Count + 1, "INP11", $"Recording tick {i.Tick} is out of sequence; expected {inputs.Count + 1}. Ticks must run consecutively from 1.");
            Require.That(i.Switch is null, "INP21", $"Recording tick {i.Tick} contains a switch. Name the plan and its tick when playing the recording instead.");
            Require.That(!i.Failed || r.Remaining == 0, "INP02", $"Recording tick {i.Tick} failed, but others follow it. A recording ends with a tick that failed.");
            inputs.Add(i);
        }
        return new Recording(of, inputs.ToArray());
    }
}

/// <summary>Computes hash-chained input digests for a world's tick history.</summary>
public static class Chain {
    public static Digest Genesis(Digest world, Digest plan) =>
        Hash.Tagged("puck.chain.genesis.v1", new ByteWriter().D(world).D(plan).ToArray());

    /// <summary>Extends the chain with input bytes. The caller verifies canonical form and supplies the next tick. Only the leading tick is checked here.</summary>
    public static Digest Next(Digest previous, Digest world, uint epoch, ulong tick, Digest plan, ReadOnlySpan<byte> input) {
        var reader = new ByteReader(input, "INP01", "TickInput");
        var actual = reader.U64("tick");
        Require.That(tick != 0 && actual == tick, "INP11",
            $"Invalid chain step for input tick `{actual}`. Expected a matching positive tick. Supplied tick is {(tick == 0 ? "zero (invalid)" : tick.ToString(CultureInfo.InvariantCulture))}. Ticks must run consecutively from 1.");
        return Hash.Tagged("puck.chain.v1", new ByteWriter().D(previous).D(world).U32(epoch).U64(tick).D(plan).U32(input.Length).Bytes(input).ToArray());
    }
}

/// <summary>Stores the scheme identifier with the signature for key rotation. The reader accepts only 96-byte P-384 signatures.</summary>
public sealed record TaggedSignature(string Scheme, byte[] Bytes) {
    public void Write(ByteWriter w) => w.Str(Scheme).U32((uint)Bytes.Length).Bytes(Bytes);

    public static TaggedSignature Read(ref ByteReader r, string record) {
        var scheme = r.Str("signature scheme", "INP01");
        var n = r.U32("signature length");
        var bytes = r.Bytes((int)Math.Min(n, int.MaxValue), "signature");
        Require.That(scheme == P384Signature.Scheme && n == P384Signature.Size, "INP17",
            $"Signature on {record} must use scheme `{P384Signature.Scheme}` with {P384Signature.Size} bytes (found `{scheme}`, {n} {(n == 1 ? "byte" : "bytes")})");
        P384Signature.CheckInput(bytes);
        return new TaggedSignature(scheme, bytes.ToArray());
    }
}

/// <summary>Represents a world authority lease record signed by the owner root or a node key.</summary>
public sealed record Lease(Digest World, uint Epoch, Digest Holder, ulong FromTick, Digest Checkpoint, Digest Previous) {
    public byte[] Body() => new ByteWriter().Bytes(Hash.Tag("puck.lease.v1")).D(World).U32(Epoch).D(Holder).U64(FromTick).D(Checkpoint).D(Previous).ToArray();
    public byte[] Signed(Digest signer, TaggedSignature signature) {
        var w = new ByteWriter().Bytes(Body()).D(signer);
        signature.Write(w);
        return w.ToArray();
    }

    public static int BodySize => Hash.Tag("puck.lease.v1").Length + 32 + 4 + 32 + 8 + 32 + 32;

    /// <summary>Decodes the unsigned lease signing body.</summary>
    public static Lease DecodeBody(ReadOnlySpan<byte> bytes) {
        var tag = Hash.Tag("puck.lease.v1");
        Require.That(bytes.Length == BodySize && bytes[..tag.Length].SequenceEqual(tag), "INP01", $"Invalid lease length or tag. Expected {BodySize} bytes with tag `puck.lease.v1`, received {bytes.Length} {(bytes.Length == 1 ? "byte" : "bytes")}.");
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

/// <summary>Represents a saved world checkpoint record.</summary>
public sealed record Checkpoint(Identity Of, uint Epoch, ulong Tick, Digest Chain, Digest Plan, Fingerprint State, Digest Snapshot) {
    static byte[] Tag => [.. Hash.Tag("puck.checkpoint.v3"), 0];
    public static int Size => Tag.Length + 4 + 8 + Identity.Size + 32 + 32 + Fingerprint.Size + 32;
    public byte[] Encode() => new ByteWriter().Bytes(Tag).U32(Epoch).U64(Tick).Bytes(Of.Encode()).D(Chain).D(Plan).F(State).D(Snapshot).ToArray();

    public static Checkpoint Decode(ReadOnlySpan<byte> bytes) {
        Require.That(bytes.Length == Size && bytes[..Tag.Length].SequenceEqual(Tag), "INP01",
            $"Invalid checkpoint length or tag. Expected {Size} bytes with tag `puck.checkpoint.v3` followed by two zero bytes, received {bytes.Length} {(bytes.Length == 1 ? "byte" : "bytes")}.");
        var r = new ByteReader(bytes, "INP01", "checkpoint") { Position = Tag.Length };
        var (epoch, tick) = (r.U32("epoch"), r.U64("tick"));
        return new Checkpoint(Identity.Read(ref r), epoch, tick, r.D("chain"), r.D("plan"), r.F("state"), r.D("snapshot"));
    }
}

/// <summary>When worlds of one node tick, counted in steps that every tick rate divides (<c>spec/input.md §4</c>).</summary>
public static class Instants {
    /// <summary>The steps of a second. A tick rate divides it (<c>PLN04</c>).</summary>
    public const uint PerSecond = 50_400;

    /// <summary>
    /// Returns when the next tick of each world is due after a resume, or 0 for each if their saves are not of one instant: then all of them tick at once.
    /// Tick <c>t + 1</c> of a world is due <c>t / rate</c> seconds after its beginning.
    /// </summary>
    public static UInt128[] Due(IReadOnlyList<(ulong Tick, uint Rate)> saved) {
        static UInt128 Step(uint rate) => PerSecond / rate;
        var together = saved.All(a => a.Tick == 0 || saved.All(b => (a.Tick - 1) * Step(a.Rate) < b.Tick * Step(b.Rate)));
        return [.. saved.Select(s => together ? s.Tick * Step(s.Rate) : 0)];
    }

    /// <summary>Returns how many ticks each world plays, whose first is due at <paramref name="due"/>, until one of them has played <paramref name="ticks"/>.</summary>
    public static ulong[] Played(IReadOnlyList<UInt128> due, IReadOnlyList<uint> rates, ulong ticks) {
        var end = due.Zip(rates, (at, rate) => at + ((UInt128)(ticks - 1) * (PerSecond / rate))).Min();
        return [.. due.Zip(rates, (at, rate) => at > end ? 0 : (ulong)((end - at) / (PerSecond / rate)) + 1)];
    }
}

/// <summary>Prefixes a snapshot with its world and tick so identical arenas at different ticks hash different inputs.</summary>
public static class PlaySnapshot {
    static byte[] Tag => Hash.Tag("puck.save.v1");
    public static int HeaderSize => Tag.Length + 32 + 8;
    public static byte[] Encode(Digest world, ulong tick, ReadOnlySpan<byte> arena) => new ByteWriter().Bytes(Tag).D(world).U64(tick).Bytes(arena).ToArray();

    /// <summary>Returns the arena behind the header, which must name the checkpoint's world and tick.</summary>
    public static ReadOnlySpan<byte> Arena(Checkpoint c, ReadOnlySpan<byte> snapshot) =>
        snapshot.StartsWith(Encode(c.Of.World, c.Tick, [])) ? snapshot[HeaderSize..] : throw new Refusal("INP01", "The snapshot does not begin with the world and tick of its checkpoint.");
}

/// <summary>Represents the signing input of a node's prepare acknowledgement for a candidate plan.</summary>
public sealed record Prepare(Digest World, uint Epoch, Digest Node, Digest Predecessor, Digest Candidate, uint Status, string Reason) {
    public const uint Ready = 1, Refused = 2;
    public byte[] Body() => new ByteWriter().Bytes(Hash.Tag("puck.prepare.v1")).D(World).U32(Epoch).D(Node).D(Predecessor).D(Candidate).U32(Status).Str(Reason).ToArray();

    /// <summary>Decodes the unsigned prepare signing body.</summary>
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
        Require.That(r.Bytes(tag.Length, "tag").SequenceEqual(tag), "INP01", "Prepare body must start with `puck.prepare.v1`. Fetch the prepare record again.");
        var p = new Prepare(r.D("world"), r.U32("epoch"), r.D("node"), r.D("predecessor"), r.D("candidate"), r.U32("status"), r.Str("reason", "INP01"));
        Require.That(p.Status is Ready or Refused && (p.Status == Ready) == (p.Reason.Length == 0), "INP13", $"Invalid prepare status `{p.Status}` or reason. Use `1` with no reason or `2` with a nonempty reason.");
        return p;
    }
}

/// <summary>Represents a node's text-format release acceptance or refusal report signed with P-384.</summary>
public sealed record Report(Digest World, Digest Node, uint Epoch, Digest Release, Digest Plan, bool Accepted, ulong? Tick, string Reason) {
    public string SigningInput() {
        Require.That(Accepted ? Tick.HasValue && Reason.Length == 0
            : Reason.Length > 0 && Reason.All(c => c is >= ' ' and <= '~'), "INP12",
            "Report outcome requires an accepted tick with no reason, or a refusal with one printable ASCII reason.");
        var outcome = Accepted ? $"accepted {Tick}" : $"refused {(Tick is { } t ? t.ToString(CultureInfo.InvariantCulture) : "prepare")} {Reason}";
        return $"puck-report 1\nworld {World}\nnode {Node}\nepoch {Epoch}\nrelease {Release}\nplan {Plan}\noutcome {outcome}\n";
    }

    /// <summary>Returns the canonical report text followed by its <c>signature</c> line.</summary>
    public string Text(ReadOnlySpan<byte> signature) => SigningInput() + $"signature {P384Signature.Scheme} {Convert.ToHexStringLower(signature)}\n";

    public static (Report Report, byte[] Signature) Decode(ReadOnlySpan<byte> bytes) {
        Require.That(!bytes.ContainsAnyInRange((byte)128, byte.MaxValue), "INP12",
            "Report contains non-ASCII bytes. Encode the report as ASCII.");
        return Decode(Encoding.ASCII.GetString(bytes));
    }

    /// <summary>Parses a signed report text and returns the report and its 96-byte P-384 signature.</summary>
    public static (Report Report, byte[] Signature) Decode(string text) {
        int at = text.LastIndexOf("\nsignature ", StringComparison.Ordinal) + 1;
        Require.That(at > 0 && text.EndsWith('\n'), "INP12", "Report must end with an LF-terminated `signature` line.");
        var report = ParseBody(text[..at]);
        var sig = text[(at + "signature ".Length)..^1].Split(' ');
        Require.That(sig.Length == 2 && sig[0] == P384Signature.Scheme && sig[1].Length == 2 * P384Signature.Size && Hex.IsLower(sig[1]), "INP17",
            $"Report signature must use `{P384Signature.Scheme}` with {2 * P384Signature.Size} lowercase hex digits");
        var signature = Convert.FromHexString(sig[1]);
        P384Signature.CheckInput(signature);
        return (report, signature);
    }

    public static Report ParseBody(string text) {
        var lines = text.Split('\n');
        Require.That(lines.Length == 8 && lines[^1] == "", "INP12", "Report body must contain exactly seven LF-terminated lines.");
        string Line(int n, string key) {
            var l = lines[n];
            Require.That(l.StartsWith(key + " ", StringComparison.Ordinal), "INP12", $"Report line {n + 1} is `{l}`; expected `{key} ...`");
            return l[(key.Length + 1)..];
        }
        Require.That(lines[0] == "puck-report 1", "INP12", $"Report line 1 is `{lines[0]}`; expected `puck-report 1`");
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
            Require.That(outcome.StartsWith("refused ", StringComparison.Ordinal), "INP12", $"Report line 7 is `outcome {outcome}`; expected `outcome accepted <tick>` or `outcome refused <tick|prepare> <reason>`");
            var rest = outcome[8..];
            var space = rest.IndexOf(' ');
            Require.That(space > 0 && space < rest.Length - 1, "INP12", $"Report line 7 refusal `outcome {outcome}` requires a tick or `prepare` followed by a reason");
            var when = rest[..space];
            report = new Report(world, node, (uint)epoch, release, plan, false, when == "prepare" ? null : Decimal(when, 7), rest[(space + 1)..]);
        }
        Require.That(report.SigningInput() == text, "INP12", "Report body is not in canonical form.");
        return report;
    }

    static ulong Decimal(string s, int line) {
        var ok = s.Length > 0 && s.All(char.IsAsciiDigit) && (s == "0" || s[0] != '0') && ulong.TryParse(s, CultureInfo.InvariantCulture, out _);
        Require.That(ok, "INP12", $"Report line {line} requires a decimal `u64` without leading zeros, found `{s}`");
        return ulong.Parse(s, CultureInfo.InvariantCulture);
    }

    public static string Utf8(byte[] b) => Encoding.UTF8.GetString(b);
}
