using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Provides runtime helper routines for 128-bit operations and direction normalization.
/// </summary>
/// <remarks>
/// Unsigned 128-by-64 division uses one or two hardware divides. A wider divisor takes one divide and a decrement bounded at zero
/// to make the estimate exact or one low (Warren, <i>Hacker’s Delight</i>, 2nd ed., §9-5). Compare compiler-rt’s <c>__udivmodti4</c>.
/// <see cref="Direction"/> also emits machine code directly. The other helpers compile from PIR.
/// </remarks>
public static class Routines {
    const string Prefix = "wide ";
    public const string Divide = "divide";

    public static Symbol Symbol(string name) => new(SymbolKind.Function, Prefix + name);
    public static bool Names(Symbol s) => s.Kind == SymbolKind.Function && s.Name.StartsWith(Prefix, StringComparison.Ordinal);

    public static FunctionCode? Make(string name, Convention platform) {
        if (!name.StartsWith(Prefix, StringComparison.Ordinal)) {
            return null;
        }
        if (name == Prefix + Divide) {
            var (code, hints) = MakeDivide();
            return new FunctionCode(name, code, [], null, 8, []) { Hints = hints };
        }
        for (var lanes = 2; lanes <= 4; lanes++) {
            if (name == Prefix + Direction.Name(lanes)) return Direction.Make(name, lanes);
        }
        return Emitter.Emit(Selector.Select(Written.Value, Written.Value.Functions.First(f => f.Name == name[Prefix.Length..]), true, platform)) with { Name = name };
    }

    /// <summary>Computes unsigned <c>rsi:rdi ÷ rcx:rdx</c> (nonzero divisor), returning quotient in <c>rdx:rax</c> and remainder in <c>r9:r8</c> using only caller-saved registers.</summary>
    static (byte[] Code, Hints Hints) MakeDivide() {
        var a = new Assembler();
        const Gpr Rax = Gpr.Rax, Rdx = Gpr.Rdx, Rcx = Gpr.Rcx, Rsi = Gpr.Rsi, Rdi = Gpr.Rdi, R8 = Gpr.R8, R9 = Gpr.R9, R10 = Gpr.R10, R11 = Gpr.R11;
        var (two, more) = (a.NewLabel(), a.NewLabel());
        a.Move(R8, Rdx);
        a.Test(Rcx, Rcx);
        a.Jump(Cc.NotEqual, two);
        a.Arith(Alu.Cmp, Rsi, R8);
        a.Jump(Cc.AboveEqual, more);
        a.Move(Rax, Rdi);                                              // Quotient fits in 64 bits.
        a.Move(Rdx, Rsi);
        a.Divide(R8, false, Assembler.LongQuotient);
        a.Move(R8, Rdx);
        a.Zero(R9);
        a.Zero(Rdx);
        a.Return();
        a.Bind(more);
        a.Move(Rax, Rsi);
        a.Zero(Rdx);
        a.Divide(R8, false, Assembler.LongQuotient);
        a.Move(R10, Rax);                                              // High quotient word; rdx holds remainder < divisor.
        a.Move(Rax, Rdi);
        a.Divide(R8, false, Assembler.LongQuotient);
        a.Move(R8, Rdx);
        a.Zero(R9);
        a.Move(Rdx, R10);
        a.Return();
        a.Bind(two);
        a.LeadingZeros(R10, Rcx);                                      // Normalization shift n
        a.Move(R11, R10);
        a.Not(R11);                                                    // 63 - n (masked shift count)
        a.Move(Rax, R8);
        a.Shifted(Shift.Right, Rax, 1);
        a.Shifted(Shift.Right, Rax, Rax, R11);
        a.Shifted(Shift.Left, R9, Rcx, R10);
        a.Arith(Alu.Or, R9, Rax);                                      // Top 64 bits of divisor shifted left by n
        a.Move(Rax, Rdi);
        a.Move(Rdx, Rsi);
        a.ShiftRightDouble(Rax, Rdx, 1);
        a.Shifted(Shift.Right, Rdx, 1);                                // Halve dividend so trial quotient fits in 64 bits.
        a.Divide(R9, false, Assembler.LongQuotient);
        a.Shifted(Shift.Right, Rax, Rax, R11);
        a.Arith(Alu.Cmp, Rax, 1);
        a.Arith(Alu.Adc, Rax, -1);                                     // Subtract 1 (floor at 0) so estimate never exceeds true quotient.
        a.Move(R10, Rax);
        a.MultiplyWide(R8, false);
        a.Move(R9, R10);
        a.Multiply(R9, Rcx);
        a.Arith(Alu.Add, Rdx, R9);
        a.Arith(Alu.Sub, Rdi, Rax);
        a.Arith(Alu.Sbb, Rsi, Rdx);                                    // Remainder for the trial quotient
        a.Move(Rax, Rdi);
        a.Move(Rdx, Rsi);
        a.Arith(Alu.Sub, Rax, R8);
        a.Arith(Alu.Sbb, Rdx, Rcx);
        a.Select(Cc.AboveEqual, Rdi, Rax);
        a.Select(Cc.AboveEqual, Rsi, Rdx);
        a.Arith(Alu.Sbb, R10, -1);                                     // Add 1 if remainder was still >= divisor.
        a.Move(Rax, R10);
        a.Move(R8, Rdi);
        a.Move(R9, Rsi);
        a.Zero(Rdx);
        a.Return();
        return (a.Finish().Code, a.Hints);
    }

    /// <summary>Lazily parsed and verified PIR module containing the helper routines.</summary>
    public static readonly Lazy<Module> Written = new(() => {
        var m = Pir.Parser.Parse(Text);
        Verifier.Verify(m);
        return m;
    });

    /// <summary>PIR snippet converting signed inputs to unsigned magnitudes and XORed sign flag.</summary>
    const string Magnitudes = """
          %zero = const i128 0
          %an = lt %a, %zero
          %bn = lt %b, %zero
          %am = sub.wrap %zero, %a
          %bm = sub.wrap %zero, %b
          %as = select %an, %am, %a
          %bs = select %bn, %bm, %b
          %au = wrap u128, %as
          %bu = wrap u128, %bs
          %other = xor %an, %bn

        """;

    const string Most = "340282366920938463463374607431768211455";

    const string Text = $$"""
        module wide

        # Exact unless both high words count, or what they make across does not fit the high word, or the sum passes the top.
        fn @mul_sat_u128(%a: u128, %b: u128) -> (u128) effect pure {
          %zero = const u128 0
          %most = const u128 {{Most}}
          %word = const u128 64
          %ah = shr %a, %word
          %bh = shr %b, %word
          %a0 = wrap u64, %a
          %a1 = wrap u64, %ah
          %b0 = wrap u64, %b
          %b1 = wrap u64, %bh
          %low = mul.wide %a0, %b0
          %x = mul.wide %a1, %b0
          %y = mul.wide %a0, %b1
          %ax = ne %ah, %zero
          %bx = ne %bh, %zero
          %both = and %ax, %bx
          %across = or %x, %y
          %top = shr %across, %word
          %past = ne %top, %zero
          %up = shl.wrap %across, %word
          %sum = add.wrap %low, %up
          %round = lt %sum, %low
          %p = or %both, %past
          %over = or %p, %round
          %r = select %over, %most, %sum
          return %r
        }

        fn @mul_sat_i128(%a: i128, %b: i128) -> (i128) effect pure {
        {{Magnitudes}}
          %one = const u128 1
          %none = const u128 0
          %most = const u128 170141183460469231731687303715884105727
          %p = mul.sat %au, %bu
          %extra = select %other, %one, %none
          %limit = add.wrap %most, %extra
          %held = min %p, %limit
          %s = wrap i128, %held
          %m = sub.wrap %zero, %s
          %r = select %other, %m, %s
          return %r
        }

        # One rounding: the top 39 bits or more as a word, its last bit standing for every bit below, then a power of two.
        fn @float32_u128(%a: u128) -> (float32) effect floats {
          %word = const u128 64
          %zero = const u64 0
          %one = const u64 1
          %ah = shr %a, %word
          %low = wrap u64, %a
          %high = wrap u64, %ah
          %small = eq %high, %zero
          %r = if %small -> (float32) {
            %f = convert float32, %low
            yield %f
          } else {
            %edge = const u64 33554432
            %near = lt %high, %edge
            %q = if %near -> (float32) {
              %n = const u128 25
              %mask = const u64 33554431
              %scale = const float32 33554432
              %s = shr %a, %n
              %t = wrap u64, %s
              %lost = and %low, %mask
              %any = ne %lost, %zero
              %bit = select %any, %one, %zero
              %u = or %t, %bit
              %f1 = convert float32, %u
              %g1 = mul %f1, %scale
              yield %g1
            } else {
              %power = const float32 18446744073709551616
              %rest = ne %low, %zero
              %last = select %rest, %one, %zero
              %v = or %high, %last
              %f2 = convert float32, %v
              %g2 = mul %f2, %power
              yield %g2
            }
            yield %q
          }
          return %r
        }

        fn @float32_i128(%a: i128) -> (float32) effect floats {
          %zero = const i128 0
          %an = lt %a, %zero
          %am = sub.wrap %zero, %a
          %as = select %an, %am, %a
          %au = wrap u128, %as
          %f = convert float32, %au
          %m = neg %f
          %r = select %an, %m, %f
          return %r
        }
        """;
}
