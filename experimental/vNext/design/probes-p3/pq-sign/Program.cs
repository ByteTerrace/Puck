using System.Diagnostics;
using System.Runtime.InteropServices;
using Puck.Crypto;

// Keep the 4 KiB workload and sample counts from the earlier P3 probe.
var message = new byte[4096];
for (var i = 0; i < message.Length; i++) {
    message[i] = (byte)(i * 31 + 7);
}
Console.WriteLine($"{Environment.MachineName} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture} .NET {Environment.Version} {Environment.ProcessorCount} CPUs");
var secret = EcdsaP384.NewSecretKey();
var point = EcdsaP384.PublicKey(secret);
var signature = EcdsaP384.Sign(secret, message);
Console.WriteLine($"secret {secret.Length}, point {point.Length}, signature {signature.Length} bytes");
Measure("generate", () => EcdsaP384.NewSecretKey());
Measure("sign", () => EcdsaP384.Sign(secret, message));
Measure("verify", () => {
    if (!EcdsaP384.Verify(point, message, signature)) {
        throw new InvalidOperationException("signature did not verify");
    }
});

static void Measure(string name, Action run) {
    for (int i = 0; i < 3; i++) {
        run();
    }
    var ms = new double[20];
    for (int i = 0; i < ms.Length; i++) {
        var start = Stopwatch.GetTimestamp();
        run();
        ms[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    Array.Sort(ms);
    Console.WriteLine($"{name} ms min {ms[0]:F4}, median {(ms[9] + ms[10]) / 2:F4}, max {ms[^1]:F4}");
}
