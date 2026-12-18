using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

static class Program
{
    static int Main(string[] args)
    {
        if (args is ["--noop"])
            return 0;

        Console.WriteLine($"OS: {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture} .NET {Environment.Version}");
        Console.WriteLine();

        MeasureColdDotnetStartup();
        MeasureRsa3072();
        MeasureFsync();
        return 0;
    }

    static void MeasureColdDotnetStartup()
    {
        string dll = typeof(Program).Assembly.Location;
        double RunOne()
        {
            long t0 = Stopwatch.GetTimestamp();
            using var p = Process.Start(new ProcessStartInfo("dotnet", $"\"{dll}\" --noop") { UseShellExecute = false })!;
            p.WaitForExit();
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            if (p.ExitCode != 0) throw new Exception($"noop exited {p.ExitCode}");
            return ms;
        }
        RunOne(); // warmup
        double[] samples = new double[11];
        for (int i = 0; i < samples.Length; i++) samples[i] = RunOne();
        Array.Sort(samples);
        Console.WriteLine($"[Cold dotnet CLI startup (11 runs)] min/median/max: {samples[0]:F2} / {samples[5]:F2} / {samples[10]:F2} ms");
    }

    static void MeasureRsa3072()
    {
        byte[] payload = new byte[4096];
        RandomNumberGenerator.Fill(payload);
        using var rsa = RSA.Create(3072);
        byte[] sig = rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        RSAParameters pub = rsa.ExportParameters(false);

        // Warmup
        rsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        double[] signMs = new double[21];
        double[] verifyMs = new double[21];
        for (int i = 0; i < 21; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            _ = rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            signMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

            long t1 = Stopwatch.GetTimestamp();
            if (!rsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new Exception("verify failed");
            verifyMs[i] = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
        }
        Array.Sort(signMs);
        Array.Sort(verifyMs);
        Console.WriteLine($"[RSA-3072 SHA256 Sign (4 KiB)]   min/median/max: {signMs[0]:F3} / {signMs[10]:F3} / {signMs[20]:F3} ms");
        Console.WriteLine($"[RSA-3072 SHA256 Verify (4 KiB)] min/median/max: {verifyMs[0]:F3} / {verifyMs[10]:F3} / {verifyMs[20]:F3} ms");

        // Pure BigInteger ModPow (e = 65537)
        var sInt = new BigInteger(sig, isUnsigned: true, isBigEndian: true);
        var nInt = new BigInteger(pub.Modulus!, isUnsigned: true, isBigEndian: true);
        var eInt = new BigInteger(pub.Exponent!, isUnsigned: true, isBigEndian: true);
        _ = BigInteger.ModPow(sInt, eInt, nInt);
        double[] modPowMs = new double[21];
        for (int i = 0; i < 21; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            _ = BigInteger.ModPow(sInt, eInt, nInt);
            modPowMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }
        Array.Sort(modPowMs);
        Console.WriteLine($"[BigInteger.ModPow(3072b,65537)]  min/median/max: {modPowMs[0]:F3} / {modPowMs[10]:F3} / {modPowMs[20]:F3} ms");

        // Pure 48x u64 Montgomery-free schoolbook squaring+multiply mod n (16 squarings + 1 multiply)
        Span<ulong> modLimbs = stackalloc ulong[48];
        Span<ulong> sigLimbs = stackalloc ulong[48];
        BytesToLimbs(pub.Modulus!, modLimbs);
        BytesToLimbs(sig, sigLimbs);
        Span<ulong> outLimbs = stackalloc ulong[48];
        ModPow65537Schoolbook(sigLimbs, modLimbs, outLimbs);
        // Cross-check against BigInteger
        byte[] checkBytes = new byte[384];
        LimbsToBytes(outLimbs, checkBytes);
        var checkBig = new BigInteger(checkBytes, isUnsigned: true, isBigEndian: true);
        if (checkBig != BigInteger.ModPow(sInt, eInt, nInt))
            throw new Exception("48-limb modpow mismatch");

        double[] limbMs = new double[21];
        for (int i = 0; i < 21; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            ModPow65537Schoolbook(sigLimbs, modLimbs, outLimbs);
            limbMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }
        Array.Sort(limbMs);
        Console.WriteLine($"[Pure 48-limb ModPow65537 (C#)]   min/median/max: {limbMs[0]:F3} / {limbMs[10]:F3} / {limbMs[20]:F3} ms");
    }

    static void BytesToLimbs(ReadOnlySpan<byte> bigEndian, Span<ulong> limbs)
    {
        limbs.Clear();
        for (int i = 0; i < 48; i++)
        {
            int offset = bigEndian.Length - (i + 1) * 8;
            if (offset >= 0)
                limbs[i] = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(bigEndian.Slice(offset, 8));
        }
    }

    static void LimbsToBytes(ReadOnlySpan<ulong> limbs, Span<byte> bigEndian)
    {
        for (int i = 0; i < 48; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(bigEndian.Slice((47 - i) * 8, 8), limbs[i]);
    }

    static void ModPow65537Schoolbook(ReadOnlySpan<ulong> sig, ReadOnlySpan<ulong> mod, Span<ulong> dst)
    {
        Span<ulong> cur = stackalloc ulong[48];
        Span<ulong> next = stackalloc ulong[48];
        sig.CopyTo(cur);
        for (int s = 0; s < 16; s++)
        {
            MulMod(cur, cur, mod, next);
            next.CopyTo(cur);
        }
        MulMod(cur, sig, mod, dst);
    }

    static void MulMod(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, ReadOnlySpan<ulong> mod, Span<ulong> dst)
    {
        Span<ulong> prod = stackalloc ulong[96];
        prod.Clear();
        for (int i = 0; i < 48; i++)
        {
            UInt128 carry = 0;
            for (int j = 0; j < 48; j++)
            {
                UInt128 sum = (UInt128)a[i] * b[j] + prod[i + j] + carry;
                prod[i + j] = (ulong)sum;
                carry = sum >> 64;
            }
            prod[i + 48] = (ulong)carry;
        }
        // Bit-by-bit Barrett-free reduction from bit 6143 down to 3072
        Span<ulong> rem = stackalloc ulong[49];
        rem.Clear();
        for (int bit = 6143; bit >= 0; bit--)
        {
            // Shift rem left by 1 and bring in prod[bit]
            ulong carry = (prod[bit >> 6] >> (bit & 63)) & 1;
            for (int k = 0; k < 49; k++)
            {
                ulong nextCarry = rem[k] >> 63;
                rem[k] = (rem[k] << 1) | carry;
                carry = nextCarry;
            }
            if (Ge(rem, mod))
                SubInPlace(rem, mod);
        }
        rem.Slice(0, 48).CopyTo(dst);
    }

    static bool Ge(ReadOnlySpan<ulong> rem, ReadOnlySpan<ulong> mod)
    {
        if (rem[48] != 0) return true;
        for (int i = 47; i >= 0; i--)
        {
            if (rem[i] != mod[i]) return rem[i] > mod[i];
        }
        return true;
    }

    static void SubInPlace(Span<ulong> rem, ReadOnlySpan<ulong> mod)
    {
        ulong borrow = 0;
        for (int i = 0; i < 48; i++)
        {
            UInt128 sub = (UInt128)mod[i] + borrow;
            if (rem[i] >= sub)
            {
                rem[i] -= (ulong)sub;
                borrow = 0;
            }
            else
            {
                rem[i] = (ulong)(((UInt128)1 << 64) + rem[i] - sub);
                borrow = 1;
            }
        }
        rem[48] -= borrow;
    }

    static void MeasureFsync()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "commit-probe.bin");
        byte[] rec = new byte[512];
        RandomNumberGenerator.Fill(rec);
        double[] fsyncMs = new double[21];
        for (int i = 0; i < 21; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.None))
            {
                fs.Write(rec);
                fs.Flush(flushToDisk: true);
            }
            fsyncMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }
        File.Delete(path);
        Array.Sort(fsyncMs);
        Console.WriteLine($"[512 B Create+Write+Flush(disk)]  min/median/max: {fsyncMs[0]:F3} / {fsyncMs[10]:F3} / {fsyncMs[20]:F3} ms");
    }
}
