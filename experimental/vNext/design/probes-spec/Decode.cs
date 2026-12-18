using System.Buffers.Binary;

namespace Puck.SpecProbe;

// Standalone reading of image.md §2 and input.md §2. No dependency on Formats, even for
// primitives. Emit a field transcript so the comparison checks values as well as acceptance.
internal static class Decode {
    static void Require(bool ok, string code) {
        if (!ok) throw new InvalidDataException(code);
    }

    static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    public static IEnumerable<string> Image(byte[] bytes) {
        long cursor = 0;
        ReadOnlySpan<byte> Take(long length) {
            Require(cursor + length <= bytes.Length, "PKM01");
            cursor += length;
            return bytes.AsSpan((int)(cursor - length), (int)length);
        }
        uint Word() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        void Zero(long size) => Require(!Take(size).ContainsAnyExcept((byte)0), "PKM10");
        static long Pages(long n) => (n + 4095) & ~4095L;

        Require(Take(8).SequenceEqual("PUCKPKM\u0001"u8), "PKM02");
        Require(Word() == 128 && Word() == 0 && Word() == 1 && Word() == 4096, "PKM03");
        yield return Hex(Take(32));
        yield return Hex(Take(32));
        var text = Word();
        var dataAt = Word();
        var data = Word();
        var slots = Word();
        var imports = Word();
        var exports = Word();
        var unwind = Word();
        var count = Word();
        Zero(8);
        Require(dataAt == Pages(text) && slots == dataAt + Pages(data), "PKM04");
        var extent = slots + Pages(8L * imports);
        Require(extent < 0x7ffff000, "PKM12");
        yield return $"{dataAt} {slots} {extent} {unwind} {count}";
        for (var i = 0; i < imports; ++i) {
            var contract = Hex(Take(32));
            var signature = Hex(Take(32));
            var kind = Word();
            var ordinal = Word();
            Zero(8);
            Require(kind is 1 or 2, "PKM07");
            Require(kind == 1 || (ordinal == 0 && (contract + signature).All(c => c == '0')), "PKM08");
            yield return $"import {contract} {signature} {kind} {ordinal}";
        }
        for (var i = 0; i < exports; ++i) {
            Require(Word() == i, "PKM05");
            Require(Word() == 1, "PKM03");
            var offset = Word();
            var size = Word();
            Require(offset % 16 == 0 && size > 0 && (long)offset + size <= text, "PKM06");
            yield return $"export {i} {offset} {size} {Hex(Take(32))}";
        }
        Zero(-cursor & 15);
        yield return Hex(Take(text));
        Zero(-cursor & 15);
        var start = cursor;
        yield return Hex(Take(data));
        Require(cursor == bytes.Length, "PKM11");
        if (count == 0) {
            Require(unwind == 0, "PKM09");
            yield break;
        }
        Require(unwind % 4 == 0 && unwind >= dataAt && unwind + 12L * count <= dataAt + data, "PKM09");
        cursor = start + unwind - dataAt;
        uint previous = 0;
        for (var i = 0; i < count; ++i) {
            var begin = Word();
            var end = Word();
            var info = Word();
            Require(previous <= begin && begin < end && end <= text && info % 4 == 0 &&
                info >= dataAt && info < dataAt + data, "PKM09");
            previous = end;
            yield return $"row {begin} {end} {info}";
        }
    }

    // The fixture plans all use seat 0: Stick. In ports, arrivals=0 and departures=1
    // each have four 32-byte slots, visitor=2 samples Stick. State is supplied as in .expect.
    public static IEnumerable<string> Input(byte[] bytes, string? plan, string? state, string? peer) {
        int cursor = 0;
        ReadOnlySpan<byte> Take(uint n) {
            Require(n <= bytes.Length - cursor, "INP01");
            cursor += (int)n;
            return bytes.AsSpan(cursor - (int)n, (int)n);
        }
        ushort Small() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        ulong Large() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        uint Length() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        static void Stick(ReadOnlySpan<byte> data, string code) {
            Require(data.Length == 6, code);
            Require(BinaryPrimitives.ReadInt16LittleEndian(data) != short.MinValue &&
                BinaryPrimitives.ReadInt16LittleEndian(data[2..]) != short.MinValue, "INP14");
        }
        var tick = Large();
        var flags = Take(1)[0];
        Require(flags <= 1, "INP02");
        yield return $"{tick} {(flags == 1 ? Hex(Take(32)) : "none")}";
        var floors = (state ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split(':').Select(ulong.Parse).ToArray()).ToDictionary(p => p[0]);
        var source = peer;
        foreach (var list in new[] { "route", "command", "sample", "event", "ack" }) {
            int last = -1;
            ulong seq = 0;
            for (int remaining = Small(); remaining > 0; --remaining) {
                var id = Small();
                Require(id > last || (id == last && list == "event"), "INP03");
                if (plan != null && list != "command") {
                    Require(plan == "ports" && (list switch {
                        "route" => id < 2, "event" => id == 0, "ack" => id == 1, _ => id == 2
                    }), "INP06");
                }
                string fields;
                if (list == "route") {
                    fields = Hex(Take(32));
                    if (fields != peer && floors.TryGetValue(id, out var port)) {
                        if (id == 1) {
                            Require(port[1] == port[2] - 1, "INP15");
                            port[2] = 1;
                        } else source = fields;
                        port[1] = 0;
                    }
                } else if (list == "command") {
                    var cmd = Take(Small());
                    Require(cmd.ContainsAnyExcept((byte)0), "INP05");
                    if (plan != null) {
                        Require(id == 0, "INP06");
                        Stick(cmd, "INP04");
                    }
                    fields = Hex(cmd);
                } else if (list == "ack") {
                    var floor = Large();
                    if (floors.TryGetValue(id, out var outbound))
                        Require(floor > outbound[1] && floor < outbound[2], "INP09");
                    fields = floor.ToString();
                } else {
                    var sender = Hex(Take(32));
                    var number = Large();
                    var payload = Take(Length());
                    if (list == "sample") {
                        if (plan != null) Stick(payload, "INP07");
                    } else {
                        Require(id != last || number > seq, "INP03");
                        if (floors.TryGetValue(id, out var inbound)) {
                            Require(sender == source && sender.Any(c => c != '0'), "INP16");
                            var prev = id == last ? seq : inbound[1];
                            Require(number > prev && number - prev == 1 && number - inbound[1] <= 4 &&
                                payload.Length <= 32, "INP08");
                        }
                        seq = number;
                    }
                    fields = $"{sender} {number} {Hex(payload)}";
                }
                yield return $"{list} {id} {fields}";
                last = id;
            }
        }
        Require(cursor == bytes.Length, "INP10");
    }
}
