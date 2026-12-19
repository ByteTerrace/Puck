using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// An X server, a C library and event devices for os.linux's law, all of one machine that the law changes as it goes. Requests reach the server when
/// they are flushed or a reply is waited for, as Xlib's do; events come only to who selected them; and every reply, event, file and connection that is
/// handed out is counted until it is given back. Layouts and codes are xcb's, randr's and linux/input.h's, read off the headers.
/// </summary>
internal sealed unsafe class XStandIn() : StandIn(m => Compiled.Modules[m], "Linux", "Linux", Compiled) {
    const string Xcb = "libxcb.so.1", Randr = "libxcb-randr.so.0", C = "libc.so.6", Vulkan = "libvulkan.so.1";

    // Each argument's kind: p 64 bits, u 32, h 16, s 16 with a sign, b 8. What lies above is the caller's to leave as it likes.
    static readonly (string Library, string Name, string Takes)[] Called = [
        (Xcb, "xcb_connect", "pp"), (Xcb, "xcb_connection_has_error", "p"), (Xcb, "xcb_get_setup", "p"), (Xcb, "xcb_setup_roots_iterator", "p"), (Xcb, "xcb_generate_id", "p"),
        (Xcb, "xcb_create_window", "pbuusshhhhuup"), (Xcb, "xcb_change_property", "pbuuubup"), (Xcb, "xcb_intern_atom", "pbhp"), (Xcb, "xcb_intern_atom_reply", "pup"), (Xcb, "xcb_map_window", "pu"),
        (Xcb, "xcb_flush", "p"), (Xcb, "xcb_poll_for_event", "p"), (Xcb, "xcb_configure_window", "puhp"), (Xcb, "xcb_destroy_window", "pu"), (Xcb, "xcb_disconnect", "p"),
        (Xcb, "xcb_get_extension_data", "pp"), (Xcb, "xcb_change_window_attributes", "puup"), (Xcb, "xcb_translate_coordinates", "puuss"), (Xcb, "xcb_translate_coordinates_reply", "pup"),
        (Xcb, "xcb_get_property", "pbuuuuu"), (Xcb, "xcb_get_property_reply", "pup"), (Xcb, "xcb_get_property_value", "p"), (Xcb, "xcb_get_property_value_length", "p"),
        (Randr, "xcb_randr_select_input", "puh"), (Randr, "xcb_randr_get_screen_resources_current", "pu"), (Randr, "xcb_randr_get_screen_resources_current_reply", "pup"),
        (Randr, "xcb_randr_get_screen_resources_current_crtcs", "p"), (Randr, "xcb_randr_get_screen_resources_current_crtcs_length", "p"), (Randr, "xcb_randr_get_screen_resources_current_modes", "p"),
        (Randr, "xcb_randr_get_screen_resources_current_modes_length", "p"), (Randr, "xcb_randr_get_crtc_info", "puu"), (Randr, "xcb_randr_get_crtc_info_reply", "pup"),
        (C, "free", "p"), (C, "open", "puu"), (C, "ioctl", "upp"), (C, "read", "upp"), (C, "close", "u"), (C, "getenv", "p"), (C, "getpid", ""),
        (Vulkan, "vkGetInstanceProcAddr", "pp"), ("", "vkCreateXcbSurfaceKHR", "pppp"),
    ];
    static readonly Shared<Native> Functions = new("the stand-in X server's functions", () => Entries(Formats.Convention.SysV, [.. Called.Select(c => (c.Name, c.Takes.Length))]));

    public const uint Root = 0x111, Visual = 0x21, Pid = 4242, RandrEvent = 89;
    public const ulong Surface = 0x5F00000001;

    public sealed record Mode(uint Id, uint Clock, ushort Across, ushort Down, uint Flags);
    public sealed record Crtc(short X, short Y, ushort Width, ushort Height, uint Mode);

    public sealed class Pad {
        public required int Index;
        public required ulong Types, Axes;
        public required bool South;
        public required ushort Vendor, Product;
        public required (int Low, int High)[] Ranges;             // of axes 0, 1, 3 and 4
        public Queue<byte[]> Events { get; } = [];
        public bool Is => (Types & 0xA) == 0xA && (Axes & 3) == 3 && South;
        public bool Steam => (Vendor, Product) == (0x28DE, 0x11FF);
    }

    public sealed class Window {
        public required (int Width, int Height, int Depth, int Class, uint Visual, uint Back) Made;
        public int Width, Height, X, Y;
        public uint Selected;
        public bool Mapped;
        public Dictionary<string, string> Properties { get; } = [];
    }

    // ---- the machine, as the law sets it

    public bool Refused { get; init; }                            // connecting fails
    public bool HasRandr { get; init; } = true;
    public bool HasRandrLibrary { get; init; } = true;
    public string? Variable { get; init; }                        // SteamGameId
    public List<Pad> Pads { get; } = [];
    public List<Crtc> Crtcs { get; set; } = [];
    public List<Mode> Modes { get; set; } = [];
    public uint? Vrr { get; set; }
    public bool Broken { get; set; }
    public int SurfaceResult { get; init; }

    // ---- what came of it

    public Dictionary<uint, Window> Windows { get; } = [];
    public uint RootSelected { get; private set; }
    public uint RandrSelected { get; private set; }
    /// <summary>What was handed out and not given back: replies and events, files, and the connection.</summary>
    public int Held => held.Count + files.Count + (connection ? 1 : 0);

    bool connection;
    readonly HashSet<nint> held = [];
    readonly Dictionary<int, Pad> files = [];
    readonly Queue<byte[]> events = [];
    readonly List<Action> requests = [];
    readonly Dictionary<uint, Func<byte[]?>> replies = [];
    readonly List<string> atoms = [];
    uint cookies, ids, stamp = 7;
    nint randr, setup;

    public uint Atom(string name) {
        if (!atoms.Contains(name)) {
            atoms.Add(name);
        }
        return 300 + (uint)atoms.IndexOf(name);
    }

    string AtomName(uint atom) => atom switch { 4 => "ATOM", 6 => "CARDINAL", 31 => "STRING", 39 => "WM_NAME", >= 300 when atom - 300 < atoms.Count => atoms[(int)atom - 300], _ => throw new LawFailure($"{atom} is no atom") };

    public static byte[] Words(params uint[] words) => MemoryMarshal.AsBytes<uint>(words).ToArray();

    /// <summary>An event of so many words, its type with the bit that says a client sent it or without; queued for the client where it selected that.</summary>
    public void Event(bool selected, params uint[] words) {
        if (selected && !Broken) {
            events.Enqueue([.. Words(words), .. new byte[36 - (4 * words.Length)]]);
        }
    }

    /// <summary>The window manager gives the window a size and a place.</summary>
    public void Configure(uint id, int width, int height, int x, int y) {
        var w = Windows[id];
        (w.Width, w.Height, w.X, w.Y) = (width, height, x, y);
        Event((w.Selected & 0x20000) != 0, 22, id, id, 0, (ushort)x | ((uint)(ushort)y << 16), (uint)width | ((uint)height << 16));
    }

    public void Destroy(uint id) {
        var w = Windows[id];
        Windows.Remove(id);
        Event((w.Selected & 0x20000) != 0, 17, id, id);
    }

    /// <summary>The displays changed: RandR says so to who asked.</summary>
    public void Redisplay(bool screen) {
        stamp++;
        Event((RandrSelected & (screen ? 1 : 2)) != 0, RandrEvent + (screen ? 0u : 1));
    }

    public void RootProperty(string name) => Event((RootSelected & 0x400000) != 0, 28, Root, Atom(name));

    // ---- what is asked

    protected override nint Found(string from, string name) {
        if (from == Randr && !HasRandrLibrary) {
            return 0;
        }
        if ((from, name) == (Randr, "xcb_randr_id")) {
            return randr == 0 ? randr = Room(16) : randr;
        }
        return Called.Any(c => c.Library == from && c.Name == name) ? Functions.Value.Entry(name) : throw new LawFailure($"{from} has no {name}");
    }

    nint Given(byte[] bytes) {
        var at = (nint)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>((void*)at, bytes.Length));
        held.Add(at);
        return at;
    }

    void Flush() {
        foreach (var r in requests) {
            r();
        }
        requests.Clear();
    }

    uint Request(Action done) {
        if (!Broken) {
            requests.Add(done);
        }
        return ++cookies;
    }

    uint Query(Func<byte[]?> reply) {
        replies[++cookies] = reply;
        return cookies;
    }

    Window Of(uint id) => Windows.TryGetValue(id, out var w) ? w : throw new LawFailure($"0x{id:x} is no window");

    protected override ulong Asked(int which, long* given) {
        var (library, name, takes) = Called[which];
        long S(int i) => takes[i] switch { 'u' => (uint)given[i], 'h' => (ushort)given[i], 's' => (short)given[i], 'b' => (byte)given[i], _ => given[i] };
        uint U(int i) => (uint)S(i);
        byte* P(int i) => (byte*)S(i);
        string Text(int i) => Marshal.PtrToStringUTF8((nint)P(i))!;
        if (library is Xcb or Randr && name != "xcb_connect" && takes.Length > 0 && !name.Contains("_value", StringComparison.Ordinal) && !name.Contains("_current_crtcs", StringComparison.Ordinal)
            && !name.Contains("_current_modes", StringComparison.Ordinal) && name != "xcb_setup_roots_iterator" && (S(0) != 0xC0 || !connection)) {
            throw new LawFailure($"{name} on no connection that stands");
        }
        if (name.EndsWith("_reply", StringComparison.Ordinal)) {
            Flush();
            Assert.True(replies.Remove(U(1), out var reply), $"{name} waits for a reply that was asked for, once");
            return !Broken && reply!() is { } bytes ? (ulong)Given(bytes) : 0;
        }
        switch (name) {
            case "xcb_connect":
                connection = true;
                Broken |= Refused;
                return 0xC0;
            case "xcb_connection_has_error": return Broken ? 1u : 0;
            case "xcb_disconnect":
                Flush();
                connection = false;
                Windows.Clear();
                return 0;
            case "xcb_get_setup": return (ulong)(setup = Room(8));
            case "xcb_setup_roots_iterator":
                Assert.Equal(setup, (nint)S(0), "the setup's own");
                return (ulong)Room(Words(Root, 0, 0xFFFFFF, 0x0A0A0A, 0, 0, 0, 0, Visual, 0));      // root, colormap, white, black, masks, sizes, maps, visual
            case "xcb_generate_id": return 0x400000 + ++ids;
            case "xcb_create_window": {
                var (id, w) = (U(2), new Window { Made = ((int)U(6), (int)U(7), (int)U(1), (int)U(9), U(10), *(uint*)P(12)), Width = (int)U(6), Height = (int)U(7), Selected = *(uint*)(P(12) + 4) });
                Assert.Equal((Root, 0x802u), (U(3), U(11)), "a window of the root's, its back and the events it wants given");
                return Request(() => Windows.Add(id, w));
            }
            case "xcb_map_window": { var id = U(1); return Request(() => Of(id).Mapped = true); }
            case "xcb_destroy_window": { var id = U(1); return Request(() => Windows.Remove(id)); }
            case "xcb_change_window_attributes": {
                Assert.Equal((Root, 0x800u), (U(1), U(2)), "the root's events alone are asked for");
                var mask = *(uint*)P(3);
                return Request(() => RootSelected = mask);
            }
            case "xcb_randr_select_input": { var mask = U(2); return Request(() => RandrSelected = mask); }
            case "xcb_change_property": {
                Assert.Equal(0u, U(1), "a property is replaced");
                var (id, property, value) = (U(2), AtomName(U(3)), $"{AtomName(U(4))}/{U(5)}:{Convert.ToHexStringLower(new ReadOnlySpan<byte>(P(7), (int)(U(6) * U(5) / 8)))}");
                return Request(() => Of(id).Properties[property] = value);
            }
            case "xcb_configure_window": {
                Assert.Equal(0xCu, U(2), "a width and a height");
                var (id, width, height) = (U(1), *(uint*)P(3), *(uint*)(P(3) + 4));
                return Request(() => {
                    if (Windows.TryGetValue(id, out var w)) {
                        Configure(id, (int)width, (int)height, w.X, w.Y);
                    }
                });
            }
            case "xcb_flush": Flush(); return 1;
            case "xcb_poll_for_event": return !Broken && events.TryDequeue(out var e) ? (ulong)Given(e) : 0;
            case "xcb_intern_atom": { var atom = Atom(Encoding.ASCII.GetString(P(3), (int)U(2))); return Query(() => Words(1, 0, atom)); }
            case "xcb_get_extension_data": return S(1) == randr ? (ulong)Room(Words(1, 0, (HasRandr ? 1u : 0) | (140 << 8) | (RandrEvent << 16))) : throw new LawFailure("the extension is RandR");
            case "xcb_translate_coordinates": {
                var (id, x, y) = (U(1), (int)S(3), (int)S(4));
                Assert.Equal(Root, U(2), "to the root's");
                return Query(() => Windows.TryGetValue(id, out var w) ? Words(1, 0, 0, (ushort)(w.X + x) | ((uint)(ushort)(w.Y + y) << 16)) : null);
            }
            case "xcb_get_property": {
                Assert.Equal((0u, Root, Atom("STEAM_GAMESCOPE_VRR_ENABLED"), 6u, 0u), (U(1), U(2), U(3), U(4), U(5)), "the one property that is read");
                return Query(() => Vrr is { } v ? Words(1, 1, 6, 0, 1, 0, 0, 0, v) : Words(1, 0, 0, 0, 0, 0, 0, 0));
            }
            case "xcb_get_property_value": return (ulong)S(0) + 32;
            case "xcb_get_property_value_length": return *(uint*)(P(0) + 16) * 4;
            case "xcb_randr_get_screen_resources_current":
                return Query(() => [.. Words([1, 0, stamp, stamp + 1, (uint)Crtcs.Count, (uint)Modes.Count, 0, 0, .. Enumerable.Range(0, Crtcs.Count).Select(i => 60u + (uint)i)]),
                    .. Modes.SelectMany(m => Words(m.Id, 0, m.Clock, 0, m.Across, 0, m.Down, m.Flags))]);
            case "xcb_randr_get_screen_resources_current_crtcs": return (ulong)S(0) + 32;
            case "xcb_randr_get_screen_resources_current_crtcs_length": return *(uint*)(P(0) + 16);
            case "xcb_randr_get_screen_resources_current_modes": return (ulong)S(0) + 32 + (4 * *(uint*)(P(0) + 16));
            case "xcb_randr_get_screen_resources_current_modes_length": return *(uint*)(P(0) + 20);
            case "xcb_randr_get_crtc_info": {
                Assert.Equal(stamp + 1, U(2), "asked by the configuration's own time");
                var c = Crtcs[(int)U(1) - 60];
                return Query(() => Words(1, 0, 0, (ushort)c.X | ((uint)(ushort)c.Y << 16), c.Width | ((uint)c.Height << 16), c.Mode));
            }
            case "free":
                Assert.True(S(0) == 0 || held.Remove((nint)S(0)), "freed once, and what was given");
                NativeMemory.Free(P(0));
                return 0;
            case "getenv": return Text(0) == "SteamGameId" ? Variable is null ? 0 : (ulong)Room(Encoding.ASCII.GetBytes(Variable + "\0")) : throw new LawFailure($"getenv of {Text(0)}");
            case "getpid": return Pid;
            case "open": {
                Assert.Equal(0x80800u, U(1), "read only, not blocking, and not a child's");
                if (Pads.FirstOrDefault(p => Text(0) == $"/dev/input/event{p.Index}") is not { } pad) {
                    return unchecked((ulong)-1L);
                }
                files.Add(10 + pad.Index, pad);
                return 10 + (ulong)pad.Index;
            }
            case "close": return files.Remove((int)U(0)) ? 0ul : throw new LawFailure($"file {U(0)} is not open");
            case "ioctl": return Control(files[(int)U(0)], (uint)S(1), P(2));
            case "read": {
                var (pad, n) = (files[(int)U(0)], 0);
                for (; n + 24 <= S(2) && pad.Events.TryDequeue(out var one); n += 24) {
                    one.CopyTo(new Span<byte>(P(1) + n, 24));
                }
                return n == 0 ? unchecked((ulong)-1L) : (ulong)n;
            }
            case "vkGetInstanceProcAddr":
                Assert.Equal((0x77L, "vkCreateXcbSurfaceKHR"), (S(0), Text(1)), "asked of the instance by name");
                return (ulong)Functions.Value.Entry("vkCreateXcbSurfaceKHR");
            case "vkCreateXcbSurfaceKHR":
                Assert.Equal((0x77L, 0L, 1000005000, 0L, 0u, 0xC0L), (S(0), S(2), *(int*)P(1), *(long*)(P(1) + 8), *(uint*)(P(1) + 16), *(long*)(P(1) + 24)), "a surface on this connection, with nothing more");
                Assert.True(Windows.ContainsKey(*(uint*)(P(1) + 32)), "of the window that stands");
                *(ulong*)P(3) = Surface;
                return (ulong)(uint)SurfaceResult;
            default: throw new LawFailure($"{name} has no answer");
        }
    }

    /// <summary>linux/input.h's EVIOCGBIT, EVIOCGID and EVIOCGABS, by the parts of the request: which way, how many bytes, whose, and which.</summary>
    static ulong Control(Pad pad, uint request, byte* to) {
        var (way, size, of, number) = (request >> 30, (int)(request >> 16 & 0x3FFF), (char)(request >> 8 & 0xFF), (int)(request & 0xFF));
        Assert.Equal((2u, 'E'), (way, of), "an event device is only read");
        var answer = new byte[size];
        void Put(int at, ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, size - at)].CopyTo(answer.AsSpan(at));
        switch (number) {
            case 0x20: Put(0, BitConverter.GetBytes(pad.Types)); break;
            case 0x20 + 3: Put(0, BitConverter.GetBytes(pad.Axes)); break;
            case 0x20 + 1: answer[0x130 / 8] = pad.South ? (byte)1 : (byte)0; break;
            case 0x02: Put(0, [3, 0, .. BitConverter.GetBytes(pad.Vendor), .. BitConverter.GetBytes(pad.Product), 1, 0]); break;
            case 0x40 or 0x41 or 0x43 or 0x44:
                var (low, high) = pad.Ranges[number - (number > 0x42 ? 0x41 : 0x40)];
                Put(4, [.. BitConverter.GetBytes(low), .. BitConverter.GetBytes(high)]);
                break;
            default: throw new LawFailure($"no such question of a device: {request:x}");
        }
        answer.CopyTo(new Span<byte>(to, size));
        return (ulong)size;
    }

    public override void Dispose() {
        foreach (var at in held) {
            NativeMemory.Free((void*)at);
        }
        base.Dispose();
    }
}
