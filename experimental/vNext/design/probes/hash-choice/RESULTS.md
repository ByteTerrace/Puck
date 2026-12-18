# hash-choice: which hash names products, which signature signs releases

`dotnet run hash.cs` on the 4070 (Ryzen 7 7800X3D, which has the SHA extensions), .NET 11.0.101, Windows CNG provider:

    Ed25519: absent    EdDsa: absent    SHA512_256: absent    MLDsa: present    SlhDsa: present
    SHA-256 (OS provider): 2234 MB/s median of 5 over 64 MiB
    SHA-512 (OS provider):  677 MB/s median of 5 over 64 MiB

Reading: with SHA instructions SHA-256 is 3.3x faster than SHA-512, and three of the four machines have them (Zen 4 here;
the Deck's Zen 2; the Steam Machine's AMD CPU, to confirm). The 2060's i5-8400 (Coffee Lake) does not, so it runs software
SHA-256; also to measure there. Content names are SHA-256. Ed25519 (RFC 8032) is not in .NET, so the publisher and the stub
each carry our own implementation, checked against RFC 8032's test vectors; its internal SHA-512 runs only over a manifest
of a few kilobytes.
