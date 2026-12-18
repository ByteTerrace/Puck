using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Puck.Crypto;

// Sizes and times (median and max of 20 after 3 warm-ups) over a 4 KiB message, the size of a manifest.
var message = new byte[4096];
for (var i = 0; i < message.Length; i++) {
    message[i] = (byte)(i * 31 + 7);
}
Console.WriteLine($"{RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}; .NET {Environment.Version}; {Environment.ProcessorCount} cpus; {(Debugger.IsAttached ? "debugger" : "no debugger")}; optimized build {!typeof(Program).Assembly.GetCustomAttributes(typeof(DebuggableAttribute), false).Cast<DebuggableAttribute>().Any(a => a.IsJITOptimizerDisabled)}");
Console.WriteLine($"MLDsa.IsSupported {MLDsa.IsSupported}, SlhDsa.IsSupported {SlhDsa.IsSupported} (SlhDsa is [Experimental] SYSLIB5006 in .NET 11; MLDsa is not)");

var hash = Time(() => { for (var i = 0; i < 1000; i++) { SHA256.HashData(message); } });
Console.WriteLine($"SHA-256 of 4 KiB: {F(hash.Median)} us median, {F(hash.Max)} us max per hash (20 samples of 1000 hashes; {F(4096 / hash.Median)} MB/s)");

foreach (var a in new[] { MLDsaAlgorithm.MLDsa65, MLDsaAlgorithm.MLDsa87 }) {
    var sizes = $"pk {a.PublicKeySizeInBytes} B, sk {a.PrivateKeySizeInBytes} B (seed {a.PrivateSeedSizeInBytes} B), sig {a.SignatureSizeInBytes} B";
    if (!MLDsa.IsSupported) {
        Console.WriteLine($"{a.Name}: not supported here; {sizes}");
        continue;
    }
    var keygen = Time(() => MLDsa.GenerateKey(a).Dispose());
    using var key = MLDsa.GenerateKey(a);
    var signature = key.SignData(message);
    var sign = Time(() => key.SignData(message));
    using var pub = MLDsa.ImportMLDsaPublicKey(a, key.ExportMLDsaPublicKey());
    var verify = Time(() => Check(pub.VerifyData(message, signature)));
    signature[0] ^= 1;
    Check(!pub.VerifyData(message, signature));
    Console.WriteLine($"{a.Name}: {sizes}; keygen {T(keygen)}; sign {T(sign)}; verify {T(verify)}");
}
foreach (var a in new[] { SlhDsaAlgorithm.SlhDsaSha2_128s, SlhDsaAlgorithm.SlhDsaSha2_128f, SlhDsaAlgorithm.SlhDsaSha2_192f, SlhDsaAlgorithm.SlhDsaSha2_256s }) {
    var sizes = $"pk {a.PublicKeySizeInBytes} B, sk {a.PrivateKeySizeInBytes} B, sig {a.SignatureSizeInBytes} B";
    if (!SlhDsa.IsSupported) {
        Console.WriteLine($"{a.Name}: not supported by .NET here (no Windows provider); {sizes}");
        continue;
    }
    var keygen = Time(() => SlhDsa.GenerateKey(a).Dispose());
    using var key = SlhDsa.GenerateKey(a);
    var signature = key.SignData(message);
    var sign = Time(() => key.SignData(message));
    var verify = Time(() => Check(key.VerifyData(message, signature)));
    Console.WriteLine($"{a.Name}: {sizes}; keygen {T(keygen)}; sign {T(sign)}; verify {T(verify)}");
}

{
    var (secret, publicKey) = SlhDsaSha2256s.GenerateKey();
    var signature = SlhDsaSha2256s.Sign(secret, message, [], RandomNumberGenerator.GetBytes(32));
    var keygen = Time(() => SlhDsaSha2256s.GenerateKey());
    var sign = Time(() => SlhDsaSha2256s.Sign(secret, message, [], RandomNumberGenerator.GetBytes(32)));
    var verify = Time(() => Check(SlhDsaSha2256s.Verify(publicKey, message, [], signature)));
    Console.WriteLine($"SLH-DSA-SHA2-256s (Puck's C#, bootstrap/Crypto, hedged): pk {SlhDsaSha2256s.PublicKeySize} B, sk {SlhDsaSha2256s.SecretKeySize} B, sig {SlhDsaSha2256s.SignatureSize} B; keygen {T(keygen)}; sign {T(sign)}; verify {T(verify)}");
}
{
    var secret = SlhDsa256sEcdsaP384.NewSecretKey();
    var publicKey = SlhDsa256sEcdsaP384.PublicKey(secret);
    var signature = SlhDsa256sEcdsaP384.Sign(secret, message);
    var sign = Time(() => SlhDsa256sEcdsaP384.Sign(secret, message));
    var verify = Time(() => Check(SlhDsa256sEcdsaP384.Verify(publicKey, message, signature)));
    Console.WriteLine($"root composite slhdsa256s-ecdsa-p384-sha512 (Puck: SLH-DSA C# + .NET ECDsa): pk {publicKey.Length} B, sk {secret.Length} B, sig {signature.Length} B; sign {T(sign)}; verify {T(verify)}");
}
{
    var secret = MlDsa87EcdsaP384.NewSecretKey();
    var publicKey = MlDsa87EcdsaP384.PublicKey(secret);
    var signature = MlDsa87EcdsaP384.Sign(secret, message);
    var keygen = Time(() => MlDsa87EcdsaP384.PublicKey(MlDsa87EcdsaP384.NewSecretKey()));
    var sign = Time(() => MlDsa87EcdsaP384.Sign(secret, message));
    var verify = Time(() => Check(MlDsa87EcdsaP384.Verify(publicKey, message, signature)));
    Console.WriteLine($"signer composite mldsa87-ecdsa-p384-sha512 (.NET CompositeMLDsa): pk {publicKey.Length} B, sk {secret.Length} B, sig {signature.Length} B; keygen {T(keygen)}; sign {T(sign)}; verify {T(verify)}");
}

static (double Median, double Max) Time(Action action) {
    for (var i = 0; i < 3; i++) {
        action();
    }
    var ms = new double[20];
    for (var i = 0; i < ms.Length; i++) {
        var t = Stopwatch.GetTimestamp();
        action();
        ms[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
    }
    Array.Sort(ms);
    return ((ms[9] + ms[10]) / 2, ms[^1]);
}

static string F(double v) => v.ToString(v < 10 ? "0.000" : "0.0", CultureInfo.InvariantCulture);
static string T((double Median, double Max) t) => $"{F(t.Median)} ms median, {F(t.Max)} ms max";

static void Check(bool ok) {
    if (!ok) {
        throw new InvalidOperationException("a signature check gave the wrong answer");
    }
}
