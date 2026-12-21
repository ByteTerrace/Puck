using static Puck.Compiler.X64.Gpr;

namespace Puck.Compiler.X64;

/// <summary>
/// Emits a private vector-normalization helper using one reciprocal length for all lanes,
/// checking integer midpoints within 2^-29 of a tie (combined error below 2^-34 of a raw step).
/// </summary>
/// <remarks>
/// Receives and returns lanes in the same volatile registers (<c>rdi</c>, <c>rsi</c>, <c>r8</c>, <c>r9</c>).
/// </remarks>
static class Direction {
    static readonly Gpr[] Components = [Rdi, Rsi, R8, R9];
    static readonly Gpr[] Saved = [Rbx, R12, R13, R14, R15];
    public static string Name(int lanes) => $"direction{lanes}";
    public static Place[] Places(int lanes) => [.. Components[..lanes].Select(r => new Place(PlaceKind.Gpr, (int)r))];

    const Gpr Low = R12, High = R13, Scale = R14, Root = R15, Correction = Rbx;

    public static FunctionCode Make(string name, int lanes) {
        var a = new Assembler();
        var frame = new Frame(a);
        frame.Link();
        foreach (var r in Saved) frame.Push(r);
        frame.End();
        var done = a.NewLabel();
        var overflow = a.NewLabel();
        var parts = Components[..lanes];
        a.Zero(Low);
        a.Zero(High);
        foreach (var x in parts) {
            a.Move(Rax, x);
            a.MultiplyWide(Rax, true);
            a.Arith(Alu.Add, Low, Rax);
            a.Arith(Alu.Adc, High, Rdx);
        }
        if (lanes == 4) a.Jump(Cc.Below, overflow);
        a.Move(Rax, Low);
        a.Arith(Alu.Or, Rax, High);
        a.Jump(Cc.Equal, done);
        Normalize(a);
        Reciprocal(a);
        foreach (var x in parts) Component(a, x);

        a.Bind(done);
        foreach (var r in Saved.Reverse()) a.Pop(r);
        a.Pop(Rbp);
        var ret = a.Position;
        a.Return();
        if (lanes == 4) {
            // Only four copies of -2 sum to 2^128 in raw squares.
            a.Bind(overflow);
            foreach (var x in parts) a.Move(x, 0xE000000000000000);
            a.Jump(done);
        }
        var (code, fixups, place) = a.Finish();
        return new FunctionCode(name, code, fixups, frame.Unwind(place), 16 + 8 * Saved.Length, []) {
            Epilogues = [place(ret)], Hints = a.Hints,
        };
    }

    // Shift the sum left by 2k until 2^126 <= N < 2^128. Keep k for the lanes.
    static void Normalize(Assembler a) {
        a.Zero(Scale);
        a.Zero(Rax);
        a.Move(Rdx, 32);
        a.Test(High, High);
        a.Select(Cc.Equal, High, Low);
        a.Select(Cc.Equal, Low, Rax);
        a.Select(Cc.Equal, Scale, Rdx);
        a.LeadingZeros(Rcx, High);
        a.And32(Rcx, -2);
        a.Move(Rax, Rcx);
        a.Arith(Alu.Xor, Rax, 63);
        a.Shifted(Shift.Left, High, High, Rcx);
        a.Shifted(Shift.Right, Rax, Low, Rax);
        a.Shifted(Shift.Right, Rax, 1);
        a.Shifted(Shift.Left, Low, Low, Rcx);
        a.Arith(Alu.Or, High, Rax);
        a.Shifted(Shift.Right, Rcx, 1);
        a.Arith(Alu.Add, Scale, Rcx);
    }

    // R approximates 2^126 / sqrt(N) from below. The scale is 2^93.5
    // biased down by about 2^-50, including at the signed conversion limit.
    // Truncating N / 2^65 loses < 2^-61 relatively. Conversion, root and
    // division each round within 2^-53, so the bias keeps R below 2^63
    // with relative shortfall e < 2^-49. One Newton step leaves
    // e²(3 - e)/2 < 2^-97, or < 2^-35 of a raw output step.
    static void Reciprocal(Assembler a) {
        a.Move(Rax, High);
        a.Shifted(Shift.Right, Rax, 1);
        a.Move(Rdx, BitConverter.DoubleToUInt64Bits(1.4005692743696523e28));
        a.EstimateReciprocalRoot(Root, Rax, Rdx);

        // Top two words of N R², dropping less than three units there.
        a.Move(Rdx, Root);
        a.MultiplyWide(Rcx, Rbx, Rdx);
        a.Move(Rdx, Rcx);
        a.MultiplyWide(R10, R11, High);
        a.MultiplyWide(Rdx, Rax, Low);
        a.Arith(Alu.Add, R11, Rdx);
        a.Arith(Alu.Adc, R10, 0);
        a.Move(Rdx, Rbx);
        a.MultiplyWide(Rdx, Rax, High);
        a.Arith(Alu.Add, R11, Rdx);
        a.Arith(Alu.Adc, R10, 0);

        // Newton correction R (1 - N R² / 2^252) / 2, in units of 2^-47.
        a.Move(Rax, 1UL << 60);
        a.Negate(R11);
        a.Arith(Alu.Sbb, Rax, R10);
        a.ShiftRightDouble(R11, Rax, 14);
        a.Move(Rdx, Root);
        a.MultiplyWide(Correction, Rax, R11);
    }

    static void Component(Assembler a, Gpr x) {
        a.Move(R10, x);
        a.Shifted(Shift.ArithmeticRight, R10, 63);
        a.Arith(Alu.Xor, x, R10);
        a.Arith(Alu.Sub, x, R10);
        a.Shifted(Shift.Left, x, x, Scale);
        a.Move(Rdx, x);
        a.MultiplyWide(R11, Rcx, Root);
        a.MultiplyWide(Rdx, Rax, Correction);
        a.Move(Rax, Rdx);
        a.Shifted(Shift.Left, Rdx, 17);
        a.Shifted(Shift.Right, Rax, 47);
        a.Arith(Alu.Add, Rcx, Rdx);
        a.Arith(Alu.Adc, R11, Rax);
        a.Move(Rax, 1UL << 63);
        a.Arith(Alu.Add, Rcx, Rax);
        a.Arith(Alu.Adc, R11, 0);

        // The top-pair error costs < 3 * 2^-124 in the residual. Keeping
        // 110 fractional bits there, 47 in Correction and the high word of
        // x * Correction costs < 2^-45 step in total. The combined error
        // is < 2^-34 step. Recheck within 2^-29 of a midpoint (the signed
        // fraction after adding half).
        var sign = a.NewLabel();
        a.Move(Rax, Rcx);
        a.Shifted(Shift.ArithmeticRight, Rax, 32);
        a.Arith(Alu.Add, Rax, 8);
        a.Arith(Alu.Cmp, Rax, 16);
        a.Jump(Cc.AboveEqual, sign);
        // Within 2^-29 of a midpoint occurs once in 2^28 cases; mark seldom so the usual estimate predicts the jump.
        a.Bind(a.NewLabel(), seldom: true);
        Midpoint(a, x);
        a.Bind(sign);
        a.Move(x, R11);
        a.Arith(Alu.Xor, x, R10);
        a.Arith(Alu.Sub, x, R10);
    }

    // Between q-1 and q, keep q iff X² > floor(N (2q-1)² / 2^126).
    // The next lane still needs the scale, reciprocal and correction.
    static void Midpoint(Assembler a, Gpr x) {
        a.MoveWord(Xmm.X0, Scale);
        a.MoveWord(Xmm.X1, Root);
        a.MoveWord(Xmm.X2, Correction);
        a.Shifted(Shift.Right, Rcx, 63);
        a.Arith(Alu.Add, R11, Rcx);
        a.Address(Rdx, new Mem(R11, -1, R11));
        a.MultiplyWide(Rdx, Rbx, Rdx);

        // N = a + b B, odd² = c + d B. Retain the top three words.
        a.MultiplyWide(R15, R14, High);                 // b d
        a.MultiplyWide(Rdx, Rax, Low);                  // a d
        a.Move(Rcx, Rax);
        a.Arith(Alu.Add, R14, Rdx);
        a.Arith(Alu.Adc, R15, 0);
        a.Move(Rdx, Rbx);
        a.MultiplyWide(Rbx, Rax, Low);                  // a c
        a.Arith(Alu.Add, Rcx, Rbx);
        a.Arith(Alu.Adc, R14, 0);
        a.Arith(Alu.Adc, R15, 0);
        a.MultiplyWide(Rdx, Rax, High);                 // b c
        a.Arith(Alu.Add, Rcx, Rax);
        a.Arith(Alu.Adc, R14, Rdx);
        a.Arith(Alu.Adc, R15, 0);
        a.ShiftLeftDouble(R15, R14, 2);
        a.ShiftLeftDouble(R14, Rcx, 2);
        a.Move(Rdx, x);
        a.MultiplyWide(Rdx, Rax, x);
        a.Arith(Alu.Cmp, R14, Rax);
        a.Arith(Alu.Sbb, R15, Rdx);
        a.Arith(Alu.Adc, R11, -1);
        a.MoveWord(Scale, Xmm.X0);
        a.MoveWord(Root, Xmm.X1);
        a.MoveWord(Correction, Xmm.X2);
    }
}
