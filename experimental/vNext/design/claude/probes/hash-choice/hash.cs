// Probe: does .NET 11 ship Ed25519 or SHA-512/256, and how fast are SHA-256 and SHA-512 through the OS provider here?
// Usage: dotnet run hash.cs
using System.Diagnostics;
using System.Security.Cryptography;
var asm = typeof(SHA256).Assembly;
foreach (var n in new[] { "Ed25519", "EdDsa", "Ed25519PublicKey", "SHA512_256", "MLDsa", "SlhDsa" })
    Console.WriteLine($"{n}: {(asm.GetTypes().Any(t => t.Name.Contains(n, StringComparison.OrdinalIgnoreCase)) ? "present" : "absent")}");
var buf = new byte[64 << 20]; new Random(1).NextBytes(buf);
foreach (var (name, f) in new (string, Func<byte[], byte[]>)[] { ("SHA-256", SHA256.HashData), ("SHA-512", SHA512.HashData) }) {
    f(buf); var t = new List<double>();
    for (var i = 0; i < 5; i++) { var sw = Stopwatch.StartNew(); f(buf); t.Add(64 / sw.Elapsed.TotalSeconds); }
    t.Sort(); Console.WriteLine($"{name} (OS provider): {t[2]:F0} MB/s median of 5 over 64 MiB");
}
