/// <summary>
/// Products in parts of 52 bits. Column c of the product is the sum of the low halves of a[i] * b[c - i] and of the high halves of a[i] * b[c - 1 - i]. A vector holds
/// the columns next to each other, and takes for each i a window of b, which serves the low halves of a[i] and the high ones of a[i - 1].
/// </summary>
static class Parts {
    const int Room = 1024;

    /// <param name="lanes">How many parts a vector holds: 4 or 8.</param>
    public static IEnumerable<(string Shape, Code Code)> Shapes(int n, int lanes) {
        var parts = (64 * n + 51) / 52;
        var columns = (2 * parts + lanes - 1) / lanes;
        if (n <= 32) {
            foreach (var beside in new[] { 1, 2, 3, 4, 5, 6, 8, 10 }.Where(k => k <= columns))
                foreach (var sums in new[] { 1, 2, 4 })
                    foreach (var held in new[] { true, false })
                        foreach (var home in new[] { true, false })
                            if (Made(n, lanes, beside, sums, held, home, false) is { } code) yield return ($"{beside}x{sums}{(held ? " b held" : "")}{(home ? " sums held" : "")}", code);
        }
        if (n >= 11) {
            foreach (var beside in new[] { 2, 4, 6, 8, 10, 12 }.Where(k => k <= columns))
                foreach (var sums in new[] { 1, 2 })
                    if (Made(n, lanes, beside, sums, false, false, true) is { } code) yield return ($"{beside}x{sums} loop", code);
        }
    }

    /// <param name="beside">How many vectors of columns are summed side by side.</param>
    /// <param name="sums">How many sums each has, so that fewer additions wait for each other.</param>
    /// <param name="held">Whether the parts of b stay in registers, and windows are made with valignq.</param>
    /// <param name="home">Whether the columns stay in registers until they are joined.</param>
    /// <returns>The code, or null if it needs more registers than there are.</returns>
    static Code? Made(int n, int lanes, int beside, int sums, bool held, bool home, bool loop) {
        var a = new Code();
        var bytes = 8 * lanes;
        var parts = (64 * n + 51) / 52;
        var columns = (2 * parts + lanes - 1) / lanes;
        var vectors = (parts + lanes - 1) / lanes;
        var pad = (beside + 2) * bytes;
        int A = Room, B = (A + 8 * parts + bytes + 63 & -64) + (pad + 63 & -64) + 64, C = B + 8 * parts + pad + 64 + 63 & -64;
        // Both conventions leave registers 16 to 31 and 0 to 5 to the callee. The low ones need a vzeroupper.
        var free = new Stack<int>(Enumerable.Range(0, 6).Reverse().Concat(Enumerable.Range(16, 16).Reverse()));
        var short_ = false;
        var low = false;
        int Take() {
            if (free.TryPop(out var r)) { low |= r < 16; return r; }
            short_ = true;
            return 0;
        }
        void Give(int r) => free.Push(r);

        a.Number(Code.R10, a.Pool);
        // ---- cutting: part l of a vector begins at bit 52l, which is bit 0 or 4 of a byte. vpmadd52 takes no notice of what stands above 52 bits.
        var (pick, by) = (Take(), Take());
        a.LoadVector(pick, Code.R10, a.Constant([.. Enumerable.Range(0, bytes).Select(k => (byte)(52 * (k / 8) / 8 + k % 8))]), bytes);
        a.LoadVector(by, Code.R10, a.Constant([.. Enumerable.Range(0, lanes).SelectMany(l => BitConverter.GetBytes((ulong)(l & 1) * 4))]), bytes);
        void Cut(int d, int from, int t) {
            var (at, left) = (52 * lanes / 8 * t, 8 * n - 52 * lanes / 8 * t);
            if (left >= bytes) a.VM(2, 1, 0, 0x8D, d, pick, from, at, bytes);
            else {
                a.LoadMask(1, Code.R10, a.Constant((1UL << left) - 1));
                a.VM(1, 3, 0, 0x6F, d, 0, from, at, bytes, 1, true);
                a.V(2, 1, 0, 0x8D, d, pick, d, bytes);
            }
            a.V(2, 1, 1, 0x45, d, d, by, bytes);
        }
        var second = new int[vectors];
        for (var t = 0; t < vectors; t++) {
            var d = Take();
            Cut(d, Code.Rdx, t);
            a.StoreVector(Code.R9, A + bytes * t, d, bytes);
            Give(d);
            second[t] = Take();
            Cut(second[t], Code.R8, t);
            if (!held) {
                a.StoreVector(Code.R9, B + bytes * t, second[t], bytes);
                Give(second[t]);
            }
        }
        Give(by);
        Give(pick);
        var none = Take();
        a.Zero(none, bytes);
        if (!held) {
            for (var k = 1; k <= (loop ? beside + 1 : 1); k++) {
                a.StoreVector(Code.R9, B - bytes * k, none, bytes);
                a.StoreVector(Code.R9, B + bytes * (vectors + k - 1), none, bytes);
            }
        }
        if (loop) {
            a.StoreVector(Code.R9, A - bytes, none, bytes);
            a.StoreVector(Code.R9, A + bytes * vectors, none, bytes);
        }
        if (!held) Give(none);

        // ---- the columns
        void Low(int d, int f, int s) => a.V(2, 1, 1, 0xB4, d, f, s, bytes);
        void High(int d, int f, int s) => a.V(2, 1, 1, 0xB5, d, f, s, bytes);
        void Spread(int d, int at, int disp) => a.VM(2, 1, 1, 0x59, d, 0, at, disp, bytes, unit: 8);
        var column = new int[columns];
        for (var first = 0; first < columns; first += beside) {
            var count = Math.Min(beside, columns - first);
            var sum = new int[count, sums];
            for (var s = 0; s < sums; s++) for (var k = 0; k < count; k++) a.Zero(sum[k, s] = Take(), bytes);
            var turn = new int[count];
            int Next(int k) => sum[k, turn[k]++ % sums];
            int[] factor = [Take(), Take()];
            var window = Take();
            int from = Math.Max(0, lanes * first - parts + 1), to = Math.Min(parts, lanes * (first + count) - 1);
            if (from > 0 || loop) Spread(factor[1], Code.R9, A + 8 * (from - 1));
            if (loop) {
                a.Address(Code.Rax, Code.R9, A + 8 * from);
                a.Address(Code.R11, Code.R9, B + 8 * (lanes * first - from));
                a.Small(Code.Rdx, (to - from + 2) / 2);
                var top = a.Top();
                for (var step = 0; step < 2; step++) {
                    Spread(factor[step], Code.Rax, 8 * step);
                    for (var k = 0; k < count; k++) {
                        a.LoadVector(window, Code.R11, bytes * k - 8 * step, bytes);
                        Low(sum[k, 0], window, factor[step]);
                        High(sum[k, sums - 1], window, factor[1 - step]);
                    }
                }
                a.AddNumber(Code.Rax, 16);
                a.AddNumber(Code.R11, -16);
                a.Again(Code.Rdx, top);
            } else {
                for (var i = from; i <= to; i++) {
                    var (now, before) = (factor[i - from & 1], factor[i - from + 1 & 1]);
                    if (i < parts) Spread(now, Code.R9, A + 8 * i);
                    for (var k = 0; k < count; k++) {
                        var at = lanes * (first + k) - i;
                        if (at >= parts || at <= -lanes) continue;
                        var seen = window;
                        if (held) {
                            var v = at + lanes * 2;
                            var (t, r) = (v / lanes - 2, v % lanes);
                            int Of(int t) => t >= 0 && t < vectors ? second[t] : none;
                            if (r == 0) seen = Of(t); else a.V(3, 1, 1, 0x03, window, Of(t + 1), Of(t), bytes, immediate: r);
                        } else a.LoadVector(window, Code.R9, B + 8 * at, bytes);
                        if (i < parts) Low(Next(k), seen, now);
                        if (i > 0) High(Next(k), seen, before);
                    }
                }
            }
            foreach (var r in factor) Give(r);
            Give(window);
            for (var k = 0; k < count; k++) {
                for (var step = sums / 2; step > 0; step /= 2) for (var s = 0; s < step; s++) a.V(1, 1, 1, 0xD4, sum[k, s], sum[k, s], sum[k, s + step], bytes);
                for (var s = 1; s < sums; s++) Give(sum[k, s]);
                column[first + k] = sum[k, 0];
                if (home) continue;
                a.StoreVector(Code.R9, C + bytes * (first + k), sum[k, 0], bytes);
                Give(sum[k, 0]);
            }
            if (short_) return null;
        }
        if (held) { foreach (var r in second) Give(r); Give(none); }

        // A column of more than 256 halves may have more than 60 bits: what stands above 52 goes to the next column first.
        if (parts > 128) {
            var (ones52, kept, over, last, spill) = (Take(), Take(), Take(), Take(), Take());
            a.LoadVector(ones52, Code.R10, a.Constant([.. Enumerable.Range(0, lanes).SelectMany(_ => BitConverter.GetBytes((1UL << 52) - 1))]), bytes);
            a.Zero(last, bytes);
            for (var k = 0; k < columns; k++) {
                a.LoadVector(kept, Code.R9, C + bytes * k, bytes);
                a.V(1, 1, 1, 0x73, 2, over, kept, bytes, immediate: 52);
                a.V(3, 1, 1, 0x03, spill, over, last, bytes, immediate: lanes - 1);
                a.V(1, 1, 1, 0xDB, kept, kept, ones52, bytes);
                a.V(1, 1, 1, 0xD4, kept, kept, spill, bytes);
                a.StoreVector(Code.R9, C + bytes * k, kept, bytes);
                (over, last) = (last, over);
            }
            foreach (var r in new[] { ones52, kept, over, last, spill }) Give(r);
        }

        // ---- joining: the even columns begin at bytes 13 apart and do not meet, and so do the odd ones, 6 bytes and 4 bits later. So two numbers are added.
        var ones = Take();
        a.V(3, 1, 0, 0x25, ones, ones, ones, bytes, immediate: 255);
        int[] whole = [Take(), Take(), Take()], moved = [Take(), Take(), Take()], numbers = [Take(), Take()];
        var index = Take();
        if (short_) return null;
        int[] wholeIs = [-1, -1, -1], movedIs = [-1, -1, -1];
        int Column(int k, bool odd) {
            if (odd) {
                if (movedIs[k % 3] != k) {
                    if (home) a.V(1, 1, 1, 0x73, 6, moved[k % 3], column[k], bytes, immediate: 4);
                    else a.VM(1, 1, 1, 0x73, 6, moved[k % 3], Code.R9, C + bytes * k, bytes, immediate: 4);
                    movedIs[k % 3] = k;
                }
                return moved[k % 3];
            }
            if (home) return column[k];
            if (wholeIs[k % 3] != k) a.LoadVector(whole[k % 3], Code.R9, C + bytes * k, bytes);
            wholeIs[k % 3] = k;
            return whole[k % 3];
        }
        var outs = (16 * n + bytes - 1) / bytes;
        for (var v = 0; v < outs; v++) {
            for (var odd = 0; odd < 2; odd++) {
                var places = Enumerable.Range(0, bytes).Select((int Column, int Byte) (k) => {
                    var t = bytes * v + k - 6 * odd;
                    if (t < 0 || t % 13 >= 8) return (-1, 0);
                    var j = 2 * (t / 13) + odd;
                    return j < 2 * parts ? (j / lanes, 8 * (j % lanes) + t % 13) : (-1, 0);
                }).ToArray();
                int[] of = [.. places.Select(p => p.Column).Where(k => k >= 0).Distinct().Order()];
                var d = numbers[odd];
                if (of.Length == 0) { a.Zero(d, bytes); continue; }
                var with = of.Select(k => Column(k, odd == 1)).ToArray();
                byte[] Index(int first) => [.. places.Select(p => (byte)(p.Column == of[first] ? p.Byte : first + 1 < of.Length && p.Column == of[first + 1] ? p.Byte + bytes : 0))];
                ulong Mask(int first) => places.Select((p, k) => p.Column == of[first] || first + 1 < of.Length && p.Column == of[first + 1] ? 1UL << k : 0).Aggregate((x, y) => x | y);
                a.LoadVector(d, Code.R10, a.Constant(Index(0)), bytes);
                a.LoadMask(1, Code.R10, a.Constant(Mask(0)));
                if (of.Length == 1) a.V(2, 1, 0, 0x8D, d, d, with[0], bytes, 1, true);
                else a.V(2, 1, 0, 0x75, d, with[0], with[1], bytes, 1, true);
                if (of.Length == 3) {
                    a.LoadVector(index, Code.R10, a.Constant(Index(2)), bytes);
                    a.LoadMask(1, Code.R10, a.Constant(Mask(2)));
                    a.V(2, 1, 0, 0x8D, d, index, with[2], bytes, 1);
                }
            }
            // A lane carries where the sum is below a number, and hands a carry on where it is all ones: one addition of the two masks tells who gets one.
            var (total, number) = (numbers[0], numbers[1]);
            a.V(1, 1, 1, 0xD4, total, total, number, bytes);
            a.V(3, 1, 1, 0x1E, 1, total, number, bytes, immediate: 1);
            a.V(2, 1, 1, 0x29, 2, total, ones, bytes);
            a.MaskOut(Code.Rax, 1);
            a.MaskOut(Code.Rdx, 2);
            if (v == 0) a.Raw(0x44, 0x8D, 0x1C, 0x42);                    // lea r11d,[rdx+rax*2]
            else a.Raw(0x45, 0x8D, 0x1C, 0x43, 0x41, 0x01, 0xD3);         // lea r11d,[r11+rax*2]; add r11d,edx
            a.Raw(0x44, 0x31, 0xDA);                                       // xor edx,r11d
            a.MaskIn(1, Code.Rdx);
            if (v < outs - 1) a.Raw(0x41, 0xC1, 0xEB, (byte)lanes);       // shr r11d,lanes
            a.V(1, 1, 1, 0xFB, total, total, ones, bytes, 1);
            var left = 2 * n - lanes * v;
            if (left < lanes) a.LoadMask(1, Code.R10, a.Constant((1UL << left) - 1));
            a.StoreVector(Code.Rcx, bytes * v, total, bytes, left < lanes ? 1 : 0);
        }
        if (low) a.Raw(0xC5, 0xF8, 0x77);
        a.Return();
        return a;
    }
}
