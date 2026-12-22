using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Tries `property` and `example` blocks as the machine code that ships, for each instruction set that this processor runs, in a process of its own: a fault there, or a loop without an end, ends
/// that process and not puckc or the world it runs. A process takes one batch after the other until puckc ends, and batches side by side each have one.
/// </summary>
/// <remarks>
/// The parent compiles and writes the code, each block's drawn cases as the memory they lie in and its ranges where they have a product. The
/// child calls the drawn cases, and then every input where the parent asks for that, by a measure that is the same on every machine. The clock
/// only ends what does not end. The child says when a block starts and how it ends, so that after a fault the parent knows whom to suspect, has those tried one by one and the rest together.
/// </remarks>
sealed unsafe class MachineTrials {
    /// <summary>The verb by which puckc starts itself for this; it is no part of the command line.</summary>
    public const string Verb = "--trials";
    /// <summary>The processor time that the child may take between a block's start or end and the next before it is taken to be in a loop that does not end. Its own time, so that a busy machine ends nothing.</summary>
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(10);
    /// <summary>How often the parent looks at that time while it hears nothing.</summary>
    static readonly TimeSpan Look = TimeSpan.FromMilliseconds(250);
    /// <summary>The stack of each thread that runs blocks: they may hold buffers of 1 MiB each.</summary>
    const int Stack = 256 << 20;
    const int Page = 4096;
    /// <summary>The bytes of a module's cell, and their alignment.</summary>
    const int Cell = 64;

    /// <summary>One block: its function in the code, the types that function takes before the address of its report, their numbers, how many inputs there are where that is a number and whether all are tried, and the drawn cases.</summary>
    public sealed record Block(string Name, IReadOnlyList<Ty> Takes, IReadOnlyList<Edges.Part> Parts, BigInteger? All, bool Whole, int Drawn, Func<int, BigInteger[][]> Input);

    /// <summary><c>NotRun</c>: no process ran it. <c>Stopped</c>: it ended its process. <c>Endless</c>: it did not end.</summary>
    public enum Ending : byte { NotRun, Held, Failed, Stopped, Endless }
    /// <summary>How a block ended: on how many inputs it was tried, whether those were all, and the place of the first that failed. Of one that ended its process or did not end, the drawn case it was at, or -1.</summary>
    /// <param name="Isa">The instruction set of the code that ended so, or 0 where the module's code is the same for both.</param>
    public readonly record struct Outcome(Ending How, bool Whole, long Inputs, long At, uint Isa = 0);

    /// <summary>Whether this processor runs the code (<c>spec/abi.md</c> §1).</summary>
    public static bool Runs => Avx2.IsSupported && Bmi2.X64.IsSupported && Fma.IsSupported && Lzcnt.X64.IsSupported;

    /// <summary>The children that have no batch, some of them still starting.</summary>
    static readonly ConcurrentBag<Task<MachineTrials>> idle = [];
    static void Start() => idle.Add(Task.Run(() => new MachineTrials()));
    static MachineTrials Take() {
        while (idle.TryTake(out var one)) {
            if (one.Result is { child.HasExited: false } ready) return ready;
        }
        return new();
    }

    /// <summary>Ends the children without a batch but for <paramref name="but"/>, for a process that waits long for its next trials.</summary>
    public static void Rest(int but = 1) {
        while (idle.Count > but && idle.TryTake(out var one)) {
            using var child = one.Result.child;
            child.Kill();
        }
    }

    /// <summary>Starts a child if none is there, and has the back end make a function, beside other work: both take their time once, and trials will come.</summary>
    public static void Expect() {
        if (!Runs) return;
        if (idle.IsEmpty) Start();
        Task.Run(() => {
            var (x, y, sum, held) = (new Value("x", PType.U32), new Value("y", PType.U32), new Value("sum", PType.U32), new Value("held", PType.Bool));
            Instr[] body = [new Binary(sum, Arith.Add, Mode.Wrap, x, y), new Compare(held, Cmp.Lt, sum, y), new Return(new[] { held })];
            var f = new Function("first", new Pir.Binding?[2], new[] { PType.Bool }, new Pir.Binding?[1], Effect.Pure, Stage.None, null, new Region(new[] { x, y }, body), Seq<int>.Empty);
            Linker.Compile(Inliner.Run(WorkedOut.In(new Module("First", Seq<PushBlock>.Empty, new[] { f })), ["first"]), ["first"], true);
        });
    }

    /// <summary>The .NET host that runs puckc, by which it starts itself again.</summary>
    internal static string Host { get; } = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet" ? Environment.ProcessPath! : "dotnet";

    /// <summary>How puckc starts a process of its own, without a window: a <paramref name="program"/> of .NET with <paramref name="args"/>. A fault leaves no dump of it.</summary>
    /// <param name="stays">Whether it goes on when this process ends.</param>
    /// <remarks>
    /// A tool such as `dotnet-trace collect -- dotnet puckc.dll ...` gives the command a port in the environment at which .NET waits to be let go on, before any code runs. The tool lets go
    /// only the process that it started, so another one with that port would wait for ever, and could not even see that this process has ended.
    /// </remarks>
    internal static ProcessStartInfo Itself(string program, IEnumerable<string> args, bool stays = false) {
        var start = new ProcessStartInfo(Host, [program, .. args]) {
            UseShellExecute = false, CreateNoWindow = true, Environment = { ["DOTNET_DbgEnableMiniDump"] = "0" },
        };
        start.Environment.Remove("DOTNET_DiagnosticPorts");
        return stays ? start : Along(start);
    }

    /// <summary>Has the system end the process that is started so when this one ends, however it ends.</summary>
    internal static ProcessStartInfo Along(ProcessStartInfo start) {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) start.KillOnParentExit = true;
        return start;
    }

    readonly Process child;
    readonly BlockingCollection<byte[]> said = [];

    MachineTrials() {
        var start = Itself(typeof(MachineTrials).Assembly.Location, [Verb]);
        start.Environment["DOTNET_gcServer"] = "0";
        // In the directory of a command, this process would keep Windows from deleting that directory for as long as it lives.
        start.WorkingDirectory = AppContext.BaseDirectory;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        child = Process.Start(start)!;
        child.ErrorDataReceived += (_, _) => { };
        child.BeginErrorReadLine();
        new Thread(() => {
            try {
                var from = child.StandardOutput.BaseStream;
                while (true) {
                    var record = new byte[Record];
                    from.ReadExactly(record);
                    said.Add(record);
                }
            } catch (Exception e) when (e is IOException or InvalidOperationException) {
                said.CompleteAdding();
            }
        }) { IsBackground = true }.Start();
    }

    // ---- the parent

    /// <summary>Bytes of what the child says: the kind (1 started, 2 ended, 3 done, 4 at a drawn case), the block, and how it ended.</summary>
    const int Record = 1 + 4 + 1 + 1 + 8 + 8;

    /// <summary>Tries the blocks of each module. One that no process ran stays <see cref="Ending.NotRun"/>, for the interpreter.</summary>
    /// <param name="silence">The processor time after which a block does not end, if not <see cref="Silence"/>.</param>
    /// <param name="any">Whether one block that ends the process or does not end is enough to know: all that ran beside it are then said to end like it, and the rest does not run.</param>
    public static Outcome[] Try(IReadOnlyList<(Module Code, Block Block)> blocks, TimeSpan? silence = null, bool any = false) {
        if (!Runs || blocks.Count == 0) return new Outcome[blocks.Count];
        // The process starts while the code is made.
        if (idle.IsEmpty) Start();
        // A block's code for this processor has its number, and the one for the other instruction set the same number past all of those.
        // Code that calls a declared interface has no body for it here, and is no machine code.
        var images = blocks.Select((b, i) => (b.Code, b.Block, i)).Where(b => b.Code.Externals.All(e => e.Convention != Convention.Puck)).GroupBy(b => b.Code, ReferenceEqualityComparer.Instance).AsParallel().SelectMany(g => Image.Of(g.First().Code, [.. g.Select(b => (b.Block, b.i))], blocks.Count)).ToList();
        if (images.Count == 0) return new Outcome[blocks.Count];
        var isa = new uint[2 * blocks.Count];
        foreach (var image in images) foreach (var (number, _) in image.Blocks) isa[number] = image.Isa;
        var ended = new Outcome[2 * blocks.Count];
        var waiting = new Queue<HashSet<int>>([[.. images.SelectMany(i => i.Blocks).Select(b => b.Number)]]);
        while (waiting.TryDequeue(out var left)) {
            var trials = Take();
            var (finished, started, at, how) = trials.Once(images, left, ended, silence ?? Silence);
            if (finished.Count == left.Count) {
                idle.Add(Task.FromResult(trials));
                continue;
            }
            trials.child.Kill();
            trials.child.WaitForExit();
            started.ExceptWith(finished);
            // Without a suspect the process itself does not run here. A suspect alone is the one that ended it, and of several each is tried alone.
            if (started.Count == 0) break;
            if (any) {
                foreach (var suspect in started) ended[suspect] = new(how, false, 0, -1);
                break;
            }
            left.ExceptWith(started);
            var alone = started.Count == 1 && left.Count == 0;
            left.ExceptWith(finished);
            if (left.Count > 0) waiting.Enqueue(left);
            foreach (var suspect in started) {
                if (!alone) waiting.Enqueue([suspect]);
                else ended[suspect] = new(how, false, 0, at);
            }
        }
        // What this processor would run is told first, and the other code where that held.
        return [.. Enumerable.Range(0, blocks.Count).Select(i => ended[i].How == Ending.Held && isa[i + blocks.Count] != 0 && ended[i + blocks.Count].How != Ending.Held ? i + blocks.Count : i).Select(i => ended[i] with { Isa = isa[i] })];
    }

    /// <summary>Has the child try the blocks in <paramref name="left"/>, and returns those it finished and those it started, and if it did not finish all, how it ended. Of a block that is tried alone it says each drawn case before.</summary>
    (HashSet<int> Finished, HashSet<int> Started, long At, Ending How) Once(List<Image> images, HashSet<int> left, Outcome[] ended, TimeSpan silence) {
        var (finished, started, at, how) = (new HashSet<int>(), new HashSet<int>(), -1L, Ending.Stopped);
        try {
            using var request = new MemoryStream();
            var to = new BinaryWriter(request);
            to.Write(images.Count);
            foreach (var image in images) {
                to.Write(image.Executable);
                to.Write(image.Bytes.Length);
                to.Write(image.Bytes);
            }
            to.Write(left.Count);
            foreach (var (image, n) in images.Select((x, n) => (x, n))) {
                foreach (var b in image.Blocks.Where(b => left.Contains(b.Number))) {
                    to.Write(b.Number);
                    to.Write(n);
                    to.Write(b.Written);
                }
            }
            var into = child.StandardInput.BaseStream;
            into.Write(BitConverter.GetBytes((int)request.Length));
            request.WriteTo(into);
            into.Flush();
            var quiet = TimeSpan.Zero;
            TimeSpan Spent() {
                child.Refresh();
                return child.TotalProcessorTime;
            }
            while (true) {
                if (!said.TryTake(out var record, Look)) {
                    if (said.IsCompleted) break;
                    var spent = Spent();
                    if (quiet == TimeSpan.Zero) quiet = spent;
                    if (spent - quiet < silence) continue;
                    how = Ending.Endless;
                    break;
                }
                var block = BitConverter.ToInt32(record, 1);
                if (record[0] != 4) quiet = TimeSpan.Zero;
                switch (record[0]) {
                    case 1: started.Add(block); break;
                    case 4: at = BitConverter.ToInt64(record, 15); break;
                    case 2:
                        finished.Add(block);
                        ended[block] = new((Ending)record[5], record[6] != 0, BitConverter.ToInt64(record, 7), BitConverter.ToInt64(record, 15));
                        break;
                    default: return (finished, started, at, how);
                }
            }
        } catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            // The child ended while it was written to or looked at. Linux says Win32Exception until .NET has heard of the end.
        }
        return (finished, started, at, how);
    }

    /// <summary>A module's code with an entry for each block that reads its arguments from memory, and each block as the child reads it.</summary>
    sealed class Image {
        public int Executable { get; }
        public byte[] Bytes { get; }
        /// <summary>The instruction set of the code, or 0 where it is the same for both.</summary>
        public uint Isa { get; }
        public List<(int Number, byte[] Written)> Blocks { get; } = [];

        static string Entry(Block b) => $"{b.Name}{FunctionSymbol.Made}run";

        /// <summary>The code of a module as this processor runs it, and beside it the code for ISA 1 where that differs. Its blocks are numbered from <paramref name="other"/> on.</summary>
        public static IEnumerable<Image> Of(Module module, List<(Block Of, int Number)> blocks, int other) {
            var platform = OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV;
            var frames = blocks.Select(b => new Arguments(b.Of.Takes)).ToList();
            // A build folds calls of constants (WorkedOut), and so does this. An example is nothing but such calls, so its own body stays.
            var own = blocks.Select(b => b.Of.Name).Where(n => n.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
            var written = module.Functions.Where(f => own.Contains(f.Name)).ToDictionary(f => f.Name, StringComparer.Ordinal);
            var folded = WorkedOut.In(Plain(module));
            folded = folded with { Functions = folded.Functions.Select(f => written.GetValueOrDefault(f.Name) ?? f).Concat(blocks.Zip(frames, (b, f) => f.Enters(Entry(b.Of), b.Of.Name, platform))).ToArray() };
            string[] entries = [.. blocks.Select(b => Entry(b.Of))];
            var code = Linker.Both(Inliner.Run(folded, entries), [.. entries.Select(e => Thunks.Inbound(e).Name)], new Stages(), executable: true);
            if (code.Alike) return [new(code.Low, 0, blocks, frames)];
            var low = new Image(code.Low, Formats.Isa.Low, [.. blocks.Select(b => (b.Of, b.Number + (Tier.UpperRuns ? other : 0)))], frames);
            return Tier.UpperRuns ? [new(code.Upper, Formats.Isa.Upper, blocks, frames), low] : [low];
        }

        Image(MachineCode code, uint isa, List<(Block Of, int Number)> blocks, List<Arguments> frames) {
            Isa = isa;
            Executable = (code.Text.Length + Page - 1) / Page * Page;
            var cells = Executable + (code.Tables.Length + Cell - 1) / Cell * Cell;
            // The host and the functions of libraries are no part of a trial: a call of one jumps to address 0, and the interpreter says which it is.
            var nowhere = cells + Cell * code.Cells.Count;
            Bytes = new byte[nowhere + sizeof(ulong)];
            code.Text.CopyTo(Bytes, 0);
            code.Tables.CopyTo(Bytes, Executable);
            foreach (var x in code.Fixups) {
                var target = x.Target.Kind switch {
                    SymbolKind.Table => Executable + code.TableOffsets[x.Target.Name],
                    SymbolKind.Cell => cells + Cell * code.Cells.ToList().IndexOf(x.Target.Name),
                    _ => nowhere,
                };
                BitConverter.GetBytes(target + x.Past - x.Next).CopyTo(Bytes, x.At);
            }
            foreach (var ((b, number), frame) in blocks.Zip(frames)) {
                using var made = new MemoryStream();
                var to = new BinaryWriter(made);
                to.Write(code.Function(Thunks.Inbound(Entry(b)).Name).Offset);
                to.Write(frame.Size);
                to.Write(b.Drawn);
                var bytes = new byte[frame.Size];
                for (var n = 0; n < b.Drawn; n++) {
                    Array.Clear(bytes);
                    frame.Write(b.Input(n), bytes);
                    to.Write(bytes, ExampleReport.Size, frame.Size - ExampleReport.Size);
                }
                var parts = b.Whole ? b.Parts.Cast<Edges.Number>().ToList() : [];
                to.Write(parts.Count);
                foreach (var (part, item) in parts.Zip(frame.Items)) {
                    to.Write(item.At);
                    to.Write(part.Type.Kind.Size);
                    to.Write((int)part.Size);
                    to.Write(part.Closed);
                    foreach (var v in part.Closed ? part.Known : [part.Domain.Low]) to.Write(Widest(v));
                }
                made.Position = 0;
                Blocks.Add((number, made.ToArray()));
            }
        }

        /// <summary>The code as it runs on a processor without optional instructions, which is how the interpreter runs it: so every machine takes the same way.</summary>
        static Module Plain(Module m) {
            static Region Over(Region r) => r with { Body = r.Body.Select(i => i switch {
                CpuId c => new Const(c.Result, new UInt128[c.Result.Type.Lanes]),
                Xcr0 x => new Const(x.Result, new UInt128[1]),
                _ => i.Regions.Any() ? Rewrite.Map(i, v => v, v => v, Over) : i,
            }).ToArray() };
            return m with { Functions = m.Functions.Select(f => Rewrite.All(f.Body).Any(i => i is CpuId or Xcr0) ? f with { Body = Over(f.Body) } : f).ToArray() };
        }

        static byte[] Widest(BigInteger v) {
            var bytes = new byte[Kind.I256.Size];
            Int.Write(Kind.I256, v, bytes);
            return bytes;
        }
    }

    // ---- the child

    [DllImport("kernel32")] static extern uint SetErrorMode(uint mode);

    /// <summary>A block as the child holds it, and what it found.</summary>
    sealed class Asked {
        public int Number, Frame, Drawn;
        public nint Entry;
        public byte[] Cases = [];
        public (int At, int Size, int Count, byte[][] Values)[] Parts = [];
        public long All;
        /// <summary>The first place that failed so far, and how many pieces of the whole are still to be done.</summary>
        public long Wrong = long.MaxValue;
        public int Pieces;
    }

    /// <summary>Reads batches from standard input until it ends, and answers on standard output.</summary>
    public static int Serve() {
        // A fault ends this process at once, without a window that says so.
        if (OperatingSystem.IsWindows()) SetErrorMode(0x8003);
        var (input, output, batches) = (Console.OpenStandardInput(), Console.OpenStandardOutput(), new BlockingCollection<byte[]>());
        // The input ends when puckc does, and then this process ends at once, whatever loop it is in.
        new Thread(() => {
            var length = new byte[4];
            while (input.ReadAtLeast(length, 4, false) == 4) {
                var request = new byte[BitConverter.ToInt32(length)];
                if (input.ReadAtLeast(request, request.Length, false) < request.Length) break;
                batches.Add(request);
            }
            Process.GetCurrentProcess().Kill();
        }) { IsBackground = true }.Start();
        foreach (var request in batches.GetConsumingEnumerable()) Batch(new BinaryReader(new MemoryStream(request)), output);
        return 0;
    }

    static void Batch(BinaryReader from, Stream output) {
        var images = new (nint At, nuint Size)[from.ReadInt32()];
        for (var i = 0; i < images.Length; i++) {
            var (executable, size) = (from.ReadInt32(), from.ReadInt32());
            images[i] = (CodePages.Allocate((nuint)(size + Page)), (nuint)(size + Page));
            Marshal.Copy(from.ReadBytes(size), 0, images[i].At, size);
            CodePages.Protect(images[i].At, (nuint)executable, true);
        }
        void Say(byte kind, int block, Outcome how = default) {
            var record = new byte[Record];
            record[0] = kind;
            BitConverter.TryWriteBytes(record.AsSpan(1), block);
            (record[5], record[6]) = ((byte)how.How, (byte)(how.Whole ? 1 : 0));
            BitConverter.TryWriteBytes(record.AsSpan(7), how.Inputs);
            BitConverter.TryWriteBytes(record.AsSpan(15), how.At);
            lock (output) {
                output.Write(record);
                output.Flush();
            }
        }
        var jobs = new BlockingCollection<Action<nint>>();
        var (open, most) = (0, 0);
        void Add(Action<nint> job) {
            Interlocked.Increment(ref open);
            jobs.Add(job);
        }
        var blocks = new Asked[from.ReadInt32()];
        for (var i = 0; i < blocks.Length; i++) {
            var b = blocks[i] = new Asked { Number = from.ReadInt32(), Entry = images[from.ReadInt32()].At + from.ReadInt32(), Frame = from.ReadInt32(), Drawn = from.ReadInt32() };
            b.Cases = from.ReadBytes(b.Drawn * (b.Frame - ExampleReport.Size));
            b.Parts = new (int, int, int, byte[][])[from.ReadInt32()];
            b.All = b.Parts.Length > 0 ? 1 : 0;
            for (var k = 0; k < b.Parts.Length; k++) {
                var (at, size, count, closed) = (from.ReadInt32(), from.ReadInt32(), from.ReadInt32(), from.ReadBoolean());
                b.Parts[k] = (at, size, count, [.. Enumerable.Range(0, closed ? count : 1).Select(_ => from.ReadBytes(Kind.I256.Size))]);
                b.All *= count;
            }
            most = Math.Max(most, b.Frame);
            Add(frame => Draw(b, frame));
        }

        void Draw(Asked b, nint frame) {
            Say(1, b.Number);
            var size = b.Frame - ExampleReport.Size;
            var call = (delegate* unmanaged<nint, uint>)b.Entry;
            for (var n = 0; n < b.Drawn; n++) {
                if (blocks.Length == 1) Say(4, b.Number, new(Ending.NotRun, false, 0, n));
                Marshal.Copy(b.Cases, n * size, frame + ExampleReport.Size, size);
                if (call(frame) == 0) continue;
                Say(2, b.Number, new(Ending.Failed, false, n + 1, n));
                return;
            }
            if (b.All == 0) {
                Say(2, b.Number, new(Ending.Held, false, b.Drawn, 0));
                return;
            }
            if (blocks.Length == 1) Say(4, b.Number, new(Ending.NotRun, false, 0, -1));
            var pieces = b.Pieces = (int)Math.Clamp(b.All >> 12, 1, 64);
            for (var p = 0; p < pieces; p++) {
                var (first, end) = (b.All * p / pieces, b.All * (p + 1) / pieces);
                Add(other => Whole(b, other, first, end));
            }
        }

        void Whole(Asked b, nint frame, long first, long end) {
            var call = (delegate* unmanaged<nint, uint>)b.Entry;
            var digits = new int[b.Parts.Length];
            void Put(int k) {
                var (at, size, _, values) = b.Parts[k];
                // The low half of the widest number, and the high one.
                var v = stackalloc UInt128[2];
                values[values.Length > 1 ? digits[k] : 0].CopyTo(new Span<byte>(v, Kind.I256.Size));
                if (values.Length == 1 && (v[0] += (UInt128)digits[k]) < (UInt128)digits[k]) v[1]++;
                new ReadOnlySpan<byte>(v, size).CopyTo(new Span<byte>((void*)(frame + at), size));
            }
            new Span<byte>((void*)frame, b.Frame).Clear();
            var rest = first;
            for (var k = b.Parts.Length - 1; k >= 0; k--) {
                (rest, var digit) = Math.DivRem(rest, b.Parts[k].Count);
                digits[k] = (int)digit;
                Put(k);
            }
            for (var n = first; n < end && n < Volatile.Read(ref b.Wrong); n++) {
                if (call(frame) != 0) {
                    for (var was = Volatile.Read(ref b.Wrong); n < was && Interlocked.CompareExchange(ref b.Wrong, n, was) != was; was = Volatile.Read(ref b.Wrong)) { }
                    break;
                }
                // The last number turns fastest, as in Edges.Nth.
                for (var k = b.Parts.Length - 1; k >= 0; k--) {
                    var over = ++digits[k] == b.Parts[k].Count;
                    if (over) digits[k] = 0;
                    Put(k);
                    if (!over) break;
                }
            }
            if (Interlocked.Decrement(ref b.Pieces) == 0) {
                Say(2, b.Number, b.Wrong == long.MaxValue ? new(Ending.Held, true, b.All, 0) : new(Ending.Failed, true, b.Wrong + 1, b.Wrong));
            }
        }

        var threads = Enumerable.Range(0, Math.Min(Environment.ProcessorCount, Math.Max(1, blocks.Length * 4))).Select(_ => new Thread(() => {
            var frame = (nint)NativeMemory.AlignedAlloc((nuint)most, Arguments.Slot);
            foreach (var job in jobs.GetConsumingEnumerable()) {
                job(frame);
                if (Interlocked.Decrement(ref open) == 0) jobs.CompleteAdding();
            }
            NativeMemory.AlignedFree((void*)frame);
        }, Stack)).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        foreach (var (at, size) in images) CodePages.Free(at, size);
        Say(3, 0);
    }
}
