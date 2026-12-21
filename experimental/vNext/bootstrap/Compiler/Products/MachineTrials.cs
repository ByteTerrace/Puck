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
/// Tries `every` and `example` blocks as the machine code that ships, in a process of its own: a fault there, or a loop without an end, ends
/// that process and not puckc or the world it runs. The process starts once and takes one batch after the other until puckc ends.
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
    /// <summary>Room for each view's elements, and the stack of each thread that runs blocks: they may hold buffers of 1 MiB each.</summary>
    public const int Room = 1024;
    const int Stack = 256 << 20;
    /// <summary>The bytes that each number of a block's arguments may take, and their alignment: the longest vector.</summary>
    const int Slot = 64;
    const int Page = 4096;

    /// <summary>One block: its function in the code, the types that function takes before the address of its report, their numbers, how many inputs there are where that is a number and whether all are tried, and the drawn cases.</summary>
    public sealed record Block(string Name, IReadOnlyList<Ty> Takes, List<Edges.Part> Parts, BigInteger? All, bool Whole, int Drawn, Func<int, BigInteger[][]> Input);

    /// <summary><c>NotRun</c>: no process ran it. <c>Stopped</c>: it ended its process. <c>Endless</c>: it did not end.</summary>
    public enum Ending : byte { NotRun, Held, Failed, Stopped, Endless }
    /// <summary>How a block ended: on how many inputs it was tried, whether those were all, and the place of the first that failed. Of one that ended its process or did not end, the drawn case it was at, or -1.</summary>
    public readonly record struct Outcome(Ending How, bool Whole, long Inputs, long At);

    /// <summary>Whether this processor runs the code (<c>spec/abi.md</c> §1).</summary>
    public static bool Runs => Avx2.IsSupported && Bmi2.X64.IsSupported && Fma.IsSupported && Lzcnt.X64.IsSupported;

    static readonly Lock one = new();
    static MachineTrials? shared;
    /// <summary>The one child of this process, started at the first call and again after it ended.</summary>
    public static MachineTrials Shared {
        get {
            lock (one) return shared is { child.HasExited: false } ? shared : shared = new();
        }
    }

    /// <summary>Starts the child, and has the back end make a function, beside other work: both take their time once, and trials will come.</summary>
    public static void Expect() {
        if (!Runs) return;
        Task.Run(() => Shared);
        Task.Run(() => {
            var (x, y, sum, held) = (new Value("x", PType.U32), new Value("y", PType.U32), new Value("sum", PType.U32), new Value("held", PType.Bool));
            Instr[] body = [new Binary(sum, Arith.Add, Mode.Wrap, x, y), new Compare(held, Cmp.Lt, sum, y), new Return(new[] { held })];
            var f = new Function("first", new Pir.Binding?[2], new[] { PType.Bool }, new Pir.Binding?[1], Effect.Pure, Stage.None, null, new Region(new[] { x, y }, body), Seq<int>.Empty);
            Linker.Compile(Inliner.Run(WorkedOut.In(new Module("First", Seq<PushBlock>.Empty, new[] { f })), ["first"]), ["first"], true);
        });
    }

    readonly Process child;
    readonly BlockingCollection<byte[]> said = [];

    MachineTrials() {
        var here = typeof(MachineTrials).Assembly.Location;
        var host = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet" ? Environment.ProcessPath! : "dotnet";
        child = Process.Start(new ProcessStartInfo(host) {
            ArgumentList = { here, Verb }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            Environment = { ["DOTNET_gcServer"] = "0", ["DOTNET_DbgEnableMiniDump"] = "0" },
        })!;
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

    static readonly Lock running = new();

    /// <summary>Tries the blocks of each module. One that no process ran stays <see cref="Ending.NotRun"/>, for the interpreter.</summary>
    /// <param name="silence">The processor time after which a block does not end, if not <see cref="Silence"/>.</param>
    /// <param name="any">Whether one block that ends the process or does not end is enough to know: all that ran beside it are then said to end like it, and the rest does not run.</param>
    public static Outcome[] Try(IReadOnlyList<(Module Code, Block Block)> blocks, TimeSpan? silence = null, bool any = false) {
        var ended = new Outcome[blocks.Count];
        if (!Runs || blocks.Count == 0) return ended;
        // The process starts while the code is made.
        Task.Run(() => Shared);
        var images = blocks.Select((b, i) => (b.Code, b.Block, i)).GroupBy(b => b.Code, ReferenceEqualityComparer.Instance).AsParallel().Select(g => new Image(g.First().Code, [.. g.Select(b => (b.Block, b.i))])).ToList();
        var waiting = new Queue<HashSet<int>>([[.. Enumerable.Range(0, blocks.Count)]]);
        // One batch at a time, so that a child that is ended has no other work.
        lock (running) {
            while (waiting.TryDequeue(out var left)) {
                var trials = Shared;
                var (finished, started, at, how) = trials.Once(images, left, ended, silence ?? Silence);
                if (finished.Count == left.Count) continue;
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
        }
        return ended;
    }

    /// <summary>Has the child try the blocks in <paramref name="left"/>, and returns those it finished and those it started, and if it did not finish all, how it ended. Of a block that is tried alone it says each drawn case before.</summary>
    (HashSet<int> Finished, HashSet<int> Started, long At, Ending How) Once(List<Image> images, HashSet<int> left, Outcome[] ended, TimeSpan silence) {
        var (finished, started, at, how) = (new HashSet<int>(), new HashSet<int>(), -1L, Ending.Stopped);
        lock (this) {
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
            } catch (Exception e) when (e is IOException or InvalidOperationException) {
                // The child ended while it was written to or looked at.
            }
        }
        return (finished, started, at, how);
    }

    /// <summary>A module's code with an entry for each block that reads its arguments from memory, and each block as the child reads it.</summary>
    sealed class Image {
        public int Executable { get; }
        public byte[] Bytes { get; }
        public List<(int Number, byte[] Written)> Blocks { get; } = [];

        static string Entry(Block b) => $"{b.Name}{FunctionSymbol.Made}run";

        public Image(Module module, List<(Block Of, int Number)> blocks) {
            var platform = OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV;
            var frames = blocks.Select(b => new Frame(b.Of)).ToList();
            // A build folds calls of constants (WorkedOut), and so does this. An example is nothing but such calls, so its own body stays.
            var own = blocks.Select(b => b.Of.Name).Where(n => n.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
            var written = module.Functions.Where(f => own.Contains(f.Name)).ToDictionary(f => f.Name, StringComparer.Ordinal);
            var folded = WorkedOut.In(module);
            folded = folded with { Functions = folded.Functions.Select(f => written.GetValueOrDefault(f.Name) ?? f).Concat(blocks.Zip(frames, (b, f) => f.Enters(Entry(b.Of), platform))).ToArray() };
            if (Plants.Has(Plants.OtherCode)) {
                folded = folded with { Functions = folded.Functions.Select(f => f.Name.Contains(FunctionSymbol.Made, StringComparison.Ordinal) ? f : f with { Body = f.Body with { Body = f.Body.Body.Select(i => i is Binary { Op: Arith.Add } b ? b with { Op = Arith.Sub } : i).ToArray() } }).ToArray() };
            }
            string[] entries = [.. blocks.Select(b => Entry(b.Of))];
            var code = Linker.Compile(Inliner.Run(folded, entries), entries.Select(e => Thunks.Inbound(e).Name), true);
            Executable = (code.Text.Length + Page - 1) / Page * Page;
            Bytes = new byte[Executable + code.Tables.Length];
            code.Text.CopyTo(Bytes, 0);
            code.Tables.CopyTo(Bytes, Executable);
            foreach (var x in code.Fixups) {
                if (x.Target.Kind != SymbolKind.Table) throw new InvalidOperationException($"a trial cannot reach `{x.Target.Name}`");
                BitConverter.GetBytes(Executable + code.TableOffsets[x.Target.Name] + x.Past - x.Next).CopyTo(Bytes, x.At);
            }
            foreach (var ((b, number), frame) in blocks.Zip(frames)) {
                using var made = new MemoryStream();
                var to = new BinaryWriter(made);
                to.Write(code.Function(Thunks.Inbound(Entry(b)).Name).Offset);
                to.Write(frame.Size);
                to.Write(b.Drawn);
                for (var n = 0; n < b.Drawn; n++) to.Write(frame.Laid(b.Input(n)));
                var parts = b.Whole ? b.Parts : [];
                to.Write(parts.Count);
                foreach (var (part, at) in parts.Zip(frame.At)) {
                    to.Write(at);
                    to.Write(part.Type.Kind.Size);
                    to.Write((int)part.Size);
                    to.Write(part.Closed);
                    foreach (var v in part.Closed ? part.Known : [part.Domain.Low]) to.Write(Sixteen(v));
                }
                made.Position = 0;
                Blocks.Add((number, made.ToArray()));
            }
        }
        static byte[] Sixteen(BigInteger v) => BitConverter.GetBytes((UInt128)(v & UInt128.MaxValue));
    }

    /// <summary>Where a block's arguments lie: after the report, a slot for each scalar, vector, address or length, and then each view's elements.</summary>
    sealed class Frame {
        readonly Block of;
        readonly PType[] leaves;
        /// <summary>The offset of each part: of the number itself, or of the first of a view's elements.</summary>
        public List<int> At { get; } = [];
        readonly List<(int At, int Room)> views = [];
        public int Size { get; }

        static int Leaf(int n) => (ExampleReport.Size + Slot - 1) / Slot * Slot + n * Slot;

        public Frame(Block of) {
            this.of = of;
            leaves = [.. of.Takes.SelectMany(t => t.Leaves)];
            var rooms = Leaf(leaves.Length);
            for (var i = 0; i < leaves.Length; i++) {
                if (leaves[i].Kind == Kind.Ptr) {
                    // A view: its address, which the entry makes, and its length in the next slot.
                    views.Add((Leaf(++i), rooms));
                    At.Add(rooms);
                    rooms += Room;
                } else {
                    for (var k = 0; k < leaves[i].Lanes; k++) At.Add(Leaf(i) + k * leaves[i].Kind.Size);
                }
            }
            Size = rooms;
        }

        /// <summary>The frame's bytes past the report for one case.</summary>
        public byte[] Laid(BigInteger[][] input) {
            var bytes = new byte[Size - ExampleReport.Size];
            var view = 0;
            void Put(int at, BigInteger v, int size) {
                for (var b = 0; b < size; b++) bytes[at - ExampleReport.Size + b] = (byte)(v >> (8 * b) & 255);
            }
            for (var k = 0; k < of.Parts.Count; k++) {
                var size = of.Parts[k].Type.Kind.Size;
                for (var n = 0; n < input[k].Length; n++) Put(At[k] + n * size, input[k][n], size);
                if (of.Parts[k].Many) Put(views[view++].At, input[k].Length, 8);
            }
            return bytes;
        }

        /// <summary>A function from the frame's address to the block's answer: 0, or the line that does not hold.</summary>
        public Function Enters(string name, Convention platform) {
            var (frame, body, args) = (new Value("frame", PType.Ptr), new List<Instr>(), new List<Value>());
            var rooms = views.ToDictionary(v => v.At, v => v.Room);
            for (var i = 0; i < leaves.Length; i++) {
                var v = new Value($"a{i}", leaves[i]);
                body.Add(leaves[i].Kind == Kind.Ptr ? new Offset(v, frame, rooms[Leaf(i + 1)]) : new Load(v, frame, Leaf(i)));
                args.Add(v);
            }
            var line = new Value("line", PType.U32);
            body.Add(new Call(new[] { line }, of.Name, args.Append(frame).ToArray()));
            body.Add(new Return(new[] { line }));
            return new Function(name, new Pir.Binding?[1], new[] { PType.U32 }, new Pir.Binding?[1], Effect.Node, Stage.None, null, new Region(new[] { frame }, body.ToArray()), Seq<int>.Empty) { Inbound = platform };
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
                b.Parts[k] = (at, size, count, [.. Enumerable.Range(0, closed ? count : 1).Select(_ => from.ReadBytes(16))]);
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
                var v = values.Length > 1 ? BitConverter.ToUInt128(values[digits[k]]) : BitConverter.ToUInt128(values[0]) + (UInt128)digits[k];
                new ReadOnlySpan<byte>(&v, size).CopyTo(new Span<byte>((void*)(frame + at), size));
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
            var frame = (nint)NativeMemory.AlignedAlloc((nuint)most, Slot);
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
