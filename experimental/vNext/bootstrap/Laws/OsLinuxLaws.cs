using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Laws;

/// <summary>os.linux (src/os/linux) over a made-up machine, so on any. A real one runs it in the played laws (<see cref="LinuxScreen"/>).</summary>
public static unsafe class OsLinuxLaws {
    const int Capacity = 8;

    /// <summary>
    /// os.linux over a made-up machine (<see cref="XStandIn"/>) beside a model of what it owes the node, through random lives: a window opened and
    /// asked for, sized, closed, destroyed or lost, displays and pads that come in every kind, a ring that is often full, and time. After every
    /// pump the ring holds what the model says and no more; what the display is, and what the server and the files were left with, are the model's
    /// too, and after the end nothing that was handed out is still held. The rules are spec/input.md §7's and os.puck's.
    /// </summary>
    [Law("os-linux/asked")]
    public static void Asked() {
        var layout = new Layouts(StandIn.Compiled, "Linux", "OsBlock");
        Assert.True(layout.Size <= new Layouts(StandIn.Compiled, "Frames", "Area").SizeOf("os"), $"OsBlock's {layout.Size} bytes fit what the node gives it");
        const int Lives = 400;
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (var life = 0; life < Lives; life++) {
            var steps = new List<string>();
            try {
                Live(new Random(life), layout.Size, steps);
            } catch (LawFailure e) {
                throw new LawFailure($"life {life}, after {string.Join(", ", steps.TakeLast(12))}: {e.Message}");
            }
            foreach (var step in steps.Select(step => step.Split(' ')[0])) {
                seen[step] = seen.GetValueOrDefault(step) + 1;
            }
        }
        Console.WriteLine($"asked: {Lives} lives; {string.Join(", ", seen.Select(x => $"{x.Key} {x.Value}"))}");
    }

    static void Live(Random r, int blockSize, List<string> steps) {
        bool One(int of) => r.Next(of) == 0;
        var id = r.NextInt64() & (One(2) ? 0xFFFFFF : long.MaxValue);
        var game = One(3) ? null : (One(3) ? id & ~0xFF000000L | 0x02000000 : id).ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var x = new XStandIn { Variable = game, Refused = One(20), HasRandr = !One(10), HasRandrLibrary = !One(10), SurfaceResult = One(8) ? -1 : 0 };
        var (os, ring) = (x.Room(blockSize + 64), x.Room(64 + (16 * Capacity) + 64));
        new Span<byte>((void*)(os + blockSize), 64).Fill(0xA5);
        new Span<byte>((void*)(ring + 64 + (16 * Capacity)), 64).Fill(0xA5);
        *(uint*)ring = Capacity;
        long Os(string export, params long[] args) => x.Call("Linux", export, args);

        // The cards of the kernel's and what is plugged into them stay; which display is lit, by which mode, and where it stands in the root, change.
        static string Plug(int card, int crtc) => $"{(crtc == 1 ? "HDMI-A" : "DP")}-{(3 * card) + crtc + 1}";      // numbered over all cards, as the kernel does
        foreach (var card in Enumerable.Range(0, 4).Where(_ => One(2))) {
            x.Cards.Add(new() { Index = card, Crtcs = [.. Enumerable.Range(0, r.Next(1, 4)).Select(i => new XStandIn.Crtc { Id = 50u + (uint)i, Plug = Plug(card, i), Phase = (ulong)r.Next(1_000_000) })] });
        }
        void Displays() {
            var lit = One(3) ? 1 : r.Next(0, 5);
            foreach (var c in x.Cards.SelectMany(c => c.Crtcs).OrderBy(_ => r.Next())) {
                c.Lit = lit-- > 0;
                (c.Khz, c.Across, c.Down, c.Scans, c.Flags) = (One(12) ? 0 : (uint)r.Next(25_000, 1_200_000), (ushort)r.Next(700, 5000), (ushort)r.Next(500, 3000), (ushort)r.Next(3), (One(4) ? 0x10u : 0) | (One(4) ? 0x20u : 0) | 5);
                c.Varies = One(3) ? null : One(2);
            }
            var names = x.Cards.SelectMany(c => c.Crtcs).Where(c => c.Lit && !One(6)).Select(c => c.Plug).Append("gamescope").OrderBy(_ => r.Next());
            x.Monitors = [.. names.Take(r.Next(0, 5)).Select((name, i) => new XStandIn.Monitor(name, (short)(i * 1000), (short)r.Next(-300, 300), (ushort)r.Next(500, 1500), (ushort)r.Next(400, 1500), r.Next(3))).OrderBy(_ => r.Next())];
        }
        Displays();
        foreach (var index in Enumerable.Range(0, 64).OrderBy(_ => r.Next()).Take(r.Next(4)).Order()) {
            var steam = One(3);
            (int, int) Range() => r.Next(4) switch { 0 => (0, 255), 1 => (-32768, 32767), 2 => (0, 0), _ => (int.MinValue, int.MaxValue) };
            x.Pads.Add(new() { Index = index, Types = One(8) ? 3u : 0xB, Axes = One(8) ? 1u : 0x1B, South = !One(8), Vendor = (ushort)(steam ? 0x28DE : 0x45E), Product = (ushort)(steam && !One(4) ? 0x11FF : 0x28E), Ranges = [Range(), Range(), Range(), Range()] });
        }

        // ---- the window is opened
        Assert.Equal("VK_KHR_xcb_surface", Marshal.PtrToStringUTF8((nint)Os("surface_extension")), "the surface's extension");
        var (width, height) = (r.Next(1, 20000), r.Next(1, 20000));
        var title = Encoding.UTF8.GetBytes("puck")[..r.Next(1, 5)];
        x.Clock = (ulong)r.NextInt64(1_000_000_000, 1L << 50);
        var opened = Os("open", x.Table, os, width, height, x.Room(title), title.Length);
        steps.Add($"open {width}x{height}");
        if (x.Refused) {
            Assert.Equal((true, 0), (opened != 0, x.Held), "with no server, a refusal that holds nothing");
            return;
        }
        Assert.Equal(0L, opened, "the window opens");
        var started = x.Clock;
        var (window, w) = x.Windows.Single();
        Assert.Equal((Math.Min(width, 16384), Math.Min(height, 16384), 0, 1, XStandIn.Visual, 0x0A0A0Au), w.Made, "the window as it was made: its size, the root's depth, for input and output, the root's visual, black");
        static string Hex(params uint[] words) => Convert.ToHexStringLower(XStandIn.Words(words));
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal) {
            ["WM_NAME"] = $"STRING/8:{Convert.ToHexStringLower(title)}", ["WM_PROTOCOLS"] = $"ATOM/32:{Hex(x.Atom("WM_DELETE_WINDOW"))}", ["_NET_WM_PID"] = $"CARDINAL/32:{Hex(XStandIn.Pid)}",
        };
        if (game is not null) {       // the low 24 bits are a Steam app's id; type 2, in the next 8, is a shortcut, whose id is the high half
            var number = ulong.Parse(game, System.Globalization.CultureInfo.InvariantCulture);
            properties["STEAM_GAME"] = $"CARDINAL/32:{Hex((number >> 24 & 0xFF) == 2 ? (uint)(number >> 32) : (uint)number & 0xFFFFFF)}";
        }
        Assert.Equal(string.Join(' ', properties), string.Join(' ', w.Properties.OrderBy(p => p.Key, StringComparer.Ordinal)), "what the window says of itself");
        Assert.True(w.Mapped, "the window is shown");
        var mine = x.Pads.FirstOrDefault(p => p.Is && p.Steam) ?? x.Pads.FirstOrDefault(p => p.Is);
        Assert.Equal((mine is null ? 1 : 2) + x.Cards.Count, x.Held, "the connection is held, the cards, and one pad's file where there is a pad");
        Assert.Equal(x.SurfaceResult == 0 ? XStandIn.Surface : 0, (ulong)Os("surface", x.Table, os, 0x77, Os("vulkan", x.Table)), "a surface, or 0 where there is none");

        // ---- the model: what the node is owed
        var (written, read) = (0UL, 0UL);
        var owed = new Queue<(ushort Kind, ushort Code, uint Device, int Value)>();      // in the ring, unread
        var pending = new List<(int Width, int Height)>();                               // sizes the server has told
        var (asking, going) = (false, false);                                            // that it was asked to close, or is destroyed
        var (asked, destroyed, told, logs) = (false, false, false, 0);
        var sayings = new List<string>();
        var display = Lit();                                                             // the one it is on, its cycle then, and whether it varied
        var (cycle, varied, pumps) = (display?.Cycle ?? 0, display?.Varies ?? false, 0);
        var changed = false;                                                             // and that the display may have changed

        bool Put(ushort kind, ushort code, uint device, int value) {
            if (owed.Count == Capacity) {
                return false;
            }
            owed.Enqueue((kind, code, device, value));
            written++;
            return true;
        }

        void Pump() {
            var before = written;
            foreach (var (wide, high) in pending) {
                if ((wide, high) != (width, height)) {
                    (width, height) = (wide, high);
                    Put(7, 1, 0, (wide & 0x7FFF) << 16 | high);
                }
            }
            pending.Clear();
            (asked, destroyed) = (asked || asking, destroyed || going);
            var moving = changed;
            (changed, asking, going) = (false, false, false);
            if (!told && (asked || destroyed || x.Broken) && Put(7, 2, 0, 0)) {
                if (destroyed || !asked) {
                    sayings.Add(destroyed ? "another client destroyed the window" : "the X server's connection is gone");
                    told = true;
                }
                asked = false;
            }
            foreach (var e in mine?.Events.Take(32).ToArray() ?? []) {
                var (type, code, value) = (BitConverter.ToUInt16(e, 16), BitConverter.ToUInt16(e, 18), BitConverter.ToInt32(e, 20));
                if (type == 3 && code is 0 or 1 or 3 or 4) {
                    var (low, high) = mine!.Ranges[code - (code > 2 ? 1 : 0)];
                    Put(1, code, (uint)mine.Index, high <= low ? 0 : (int)((Math.Clamp(value, (long)low, high) - low) * 65534 / ((long)high - low) - 32767));
                } else if (type == 1 && code is >= 0x130 and < 0x140) {
                    Put(2, code, (uint)mine!.Index, value);
                }
            }
            var moved = Os("pump", x.Table, os, ring);
            if (moving) {
                display = Lit();
                (cycle, varied) = (display?.Cycle ?? 0, display?.Varies ?? false);
            }
            pumps++;
            Assert.True(written == before || moved != 0, "what came is said, so that the node is woken");
            Assert.Equal((written, read), (*(ulong*)(ring + 8), *(ulong*)(ring + 16)), "events written and read");
            for (var n = before; n < written; n++) {
                var (at, e) = (ring + 64 + (16 * (nint)(n % Capacity)), owed.ElementAt((int)(n - read)));
                Assert.Equal((e, (uint)((x.Clock - started) / 1_000_000)), ((*(ushort*)at, *(ushort*)(at + 2), *(uint*)(at + 4), *(int*)(at + 8)), *(uint*)(at + 12)), $"event {n}: kind, code, device and value, and the milliseconds since the window opened");
            }
            for (; logs < x.Lines.Count; logs++) {
                Assert.True(logs < sayings.Count && x.Lines[logs].StartsWith("log " + sayings[logs], StringComparison.Ordinal), $"what is said once and no more: {x.Lines[logs]}");
            }
            Assert.Equal(sayings.Count, logs, "why the window is gone is said");
        }

        // The display the window is on: the one the monitor under its centre is named after, or the first monitor; else the only one that is lit.
        XStandIn.Crtc? Lit() {
            var at = x.Windows.TryGetValue(window, out var stands) ? (stands.X, stands.Y) : (0, 0);
            var (cx, cy) = (at.Item1 + (width / 2), at.Item2 + (height / 2));
            var on = !x.HasRandr || !x.HasRandrLibrary || x.Broken ? null : x.Monitors.FirstOrDefault(m => cx >= m.X && cx < m.X + m.Width && cy >= m.Y && cy < m.Y + m.Height) ?? x.Monitors.FirstOrDefault();
            var lit = x.Cards.SelectMany(c => c.Crtcs).Where(c => c.Cycle > 0).ToList();
            return lit.FirstOrDefault(c => c.Plug == on?.Name) ?? (lit.Count == 1 ? lit[0] : null);
        }

        void Display() {
            var said = (ulong*)x.Room(32);
            new Span<ulong>(said, 4).Fill(7);
            var known = display is { Cycle: > 0 };        // and is still lit: what is not told yet, the kernel says
            Assert.Equal(known, (Os("last_refresh", x.Table, os, (nint)said) & 0xFF) != 0, "whether the last refresh is known");
            if (!known) {
                Assert.Equal((7UL, 7UL, 7UL), (said[0], said[1], said[2]), "nothing is written where it is not");
                return;
            }
            Assert.Equal(display!.Last(x.Clock), said[0], "when the display the window is on last refreshed");
            Assert.True(Math.Abs(said[1] - cycle) < 100, $"its cycle: {said[1]} ns, and its mode's {cycle:F0}");
            Assert.True(said[2] == (display.Varies == true ? 1UL : 0) || (pumps < 256 && said[2] == (varied ? 1UL : 0)), $"whether it varies, {display.Varies}, no later than 256 pumps after it changed: {said[2]}");
            Assert.Equal(7UL, said[3], "and no more is written");
        }

        // ---- its life
        for (var step = r.Next(10, 60); step > 0; step--) {
            var standing = x.Windows.ContainsKey(window) && !x.Broken;
            switch (r.Next(16)) {
                case 0 or 1 when standing: {
                    var (wide, high) = One(3) ? (x.Windows[window].Width, x.Windows[window].Height) : (r.Next(1, 16385), r.Next(1, 16385));
                    steps.Add($"size {wide}x{high}");
                    if (One(2)) {
                        Os("request_size", x.Table, os, wide, high);
                        Assert.Equal((wide, high), (x.Windows[window].Width, x.Windows[window].Height), "the size asked for reaches the server");
                    } else {
                        x.Configure(window, wide, high, r.Next(-200, 3500) - (wide / 2), r.Next(-300, 1500) - (high / 2));      // its centre on any of the displays, or on none
                    }
                    pending.Add((wide, high));
                    changed = true;
                    break;
                }
                case 2 when standing: {
                    var close = One(2);
                    steps.Add(close ? "ask-to-close" : "ping");
                    x.Event(true, 33 | 0x80 | (32 << 8), window, x.Atom("WM_PROTOCOLS"), x.Atom(close ? "WM_DELETE_WINDOW" : "_NET_WM_PING"));
                    asking |= close;
                    break;
                }
                case 3 when standing && One(6):
                    steps.Add("destroy");
                    x.Destroy(window);
                    going = true;
                    break;
                case 4 when One(6):
                    steps.Add("lose");
                    (x.Broken, changed, asking, going) = (true, false, false, false);
                    pending.Clear();          // what it had not read is lost with it
                    break;
                case 5 when !x.Broken:
                    steps.Add("redisplay");
                    (varied, pumps) = (pumps < 256 ? varied : display?.Varies == true, 0);
                    Displays();
                    x.Redisplay(One(2));
                    changed |= x.HasRandr && x.HasRandrLibrary;
                    break;
                case 6 when !x.Broken: {
                    steps.Add("other");
                    x.Event(true, x.Windows.ContainsKey(window) ? 12u : 0, window);       // an exposure, or an error
                    break;
                }
                case 7 or 8 or 9 when x.Pads.Count > 0:
                    steps.Add("pad");
                    for (var n = One(6) ? 40 : r.Next(1, 4); n > 0; n--) {
                        var type = r.Next(5) switch { 0 => 0, 1 or 2 => 1, _ => 3 };
                        var code = type == 1 ? r.Next(0x12E, 0x142) : r.Next(0, 7);
                        var e = new byte[24];
                        BitConverter.TryWriteBytes(e.AsSpan(16), (ushort)type);
                        BitConverter.TryWriteBytes(e.AsSpan(18), (ushort)code);
                        BitConverter.TryWriteBytes(e.AsSpan(20), One(4) ? r.Next() : type == 1 ? r.Next(2) : r.Next(-40000, 40000));
                        x.Pads[r.Next(x.Pads.Count)].Events.Enqueue(e);
                    }
                    break;
                case 10:
                    steps.Add("wait");
                    x.Clock += (ulong)r.NextInt64(One(5) ? 5_000_000_000_000_000 : 100_000_000);
                    break;
                case 11 or 12 when owed.Count > 0: {
                    var n = r.Next(1, owed.Count + 1);
                    steps.Add($"read {n}");
                    for (read += (ulong)n; n > 0; n--) {
                        owed.Dequeue();
                    }
                    *(ulong*)(ring + 16) = read;
                    break;
                }
                case 13:
                    steps.Add("display");
                    Display();
                    break;
                case 14 when display is not null: {
                    (varied, display.Varies, pumps) = (pumps < 256 ? varied : display.Varies == true, One(2), 0);
                    var many = One(4);
                    steps.Add(many ? "vary-long" : "vary");
                    for (var n = many ? 256 : 0; n > 0; n--) {
                        Pump();
                    }
                    Display();
                    break;
                }
                default:
                    steps.Add("pump");
                    Pump();
                    Assert.Equal(((ulong)width << 32) | (uint)height, (ulong)Os("size", os), "the size it was last told");
                    break;
            }
        }

        // ---- and its end
        var room = r.Next(0, 24);
        var value = x.Room(room + 8);
        new Span<byte>((void*)value, room + 8).Fill(0xA5);
        var length = Os("environment", x.Table, x.Room("SteamGameId\0"u8), value, room);
        var kept = game?[..Math.Min(game.Length, Math.Max(room - 1, 0))];
        Assert.Equal(room == 0 || kept is null ? 0xFFFFFFFFL : kept.Length, length, "the length of the environment's value, or that it has none");
        Assert.Equal(room == 0 || kept is null ? new string('¥', room + 8) : kept + "\0" + new string('¥', room + 7 - kept.Length), Encoding.Latin1.GetString((byte*)value, room + 8), "the value, ended, and nothing past it");
        steps.Add("end");
        foreach (var again in new[] { 1, 2 }) {
            Assert.Equal(0L, Os("close", x.Table, os), "closed");
            Assert.Equal((0, 0), (x.Held, x.Windows.Count), "replies, events, files, the connection and the window that are left");
        }
        Assert.Equal(0L, Os("last_refresh", x.Table, os, x.Room(32)) & 0xFF, "nothing is known of a display then");
        Assert.True(new ReadOnlySpan<byte>((void*)(os + blockSize), 64).IndexOfAnyExcept((byte)0xA5) < 0 && new ReadOnlySpan<byte>((void*)(ring + 64 + (16 * Capacity)), 64).IndexOfAnyExcept((byte)0xA5) < 0, "nothing is written past the block or the ring");
    }
}
