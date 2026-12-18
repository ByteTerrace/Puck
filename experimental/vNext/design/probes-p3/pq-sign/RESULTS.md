# ECDSA P-384 with SHA-384

Measured 2026-12-18 at `3d74e91060e932c1c5c88f93acc75bce10146409` on USUL-CUBE, AMD Ryzen 7 7800X3D,
16 logical CPUs, Windows 11 build 26300 x64, .NET SDK 11.0.101, runtime 11.0.1 Release.
The quiet lease measured a background baseline of 0.00 cores over 30.1 seconds.

Run from `experimental/vNext` with the current run's holder name.

```text
puck lease build --holder vnext-p3r-check-2 -- dotnet build design/probes-p3/pq-sign/PqSign.csproj -c Release -warnaserror
puck lease quiet --holder vnext-p3r-check-2 -- dotnet run --project design/probes-p3/pq-sign -c Release --no-build
```

[Program.cs](Program.cs) runs three warm-ups and 20 timed single calls per operation using
[the bootstrap implementation](../../../bootstrap/Crypto/EcdsaP384.cs). The 4 KiB message follows the original
P3 probe. Byte `i` is `(31i + 7) mod 256`. Signing imports the 48-byte secret, hashes the message, signs and
normalizes S. Verification checks the 96-byte signature, imports the 97-byte point, hashes and verifies the
same message and signature each time. The times include provider setup and disposal and exclude file I/O.

| Operation | Min (ms) | Median (ms) | Max (ms) |
|---|---:|---:|---:|
| Generate and export secret | 1.0498 | 1.0675 | 1.1137 |
| Sign | 0.8402 | 0.8505 | 0.9027 |
| Verify | 0.6342 | 0.6433 | 0.6567 |
