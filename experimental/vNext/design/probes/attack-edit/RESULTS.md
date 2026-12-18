# Partial M1 measurements

From `design/probes` at `67f9645587560b0b5a87914497ce77b819216ddd`

```powershell
puck lease build --holder vnext-attack-claude -- dotnet run -c Release --file attack-edit/edit.cs
```

Windows 11 26300, SDK 11.0.101, Ryzen 7 7800X3D, shared PC, nearby load 2–7% CPU, 13.9–14 GB free. Three warmups then ten edits. A synthetic 64 KiB image and 1204-byte plan, each edit distinct. Four separate directory stores run sequentially on the same disk. Each stage writes both temp files, hashes the source buffers, flushes to disk and renames. No LAN, server, signatures, crash durability test, compiler or frame. Layout measurement is the mean per iteration of each batch of 10,000, reordering two 16-byte fields, zeroing a new 8-byte field and hashing the block and root with a model descriptor. SHA-256 from .NET.

| Stage | Samples | Min µs | Median µs | Max µs |
|---|---:|---:|---:|---:|
| Hash image, embed digest, hash plan | 10 | 28.900 | 29.700 | 29.900 |
| Stage both in directory 0 | 10 | 1578.600 | 1727.600 | 1997.400 |
| Directory 1 | 10 | 1536.200 | 1637.550 | 1838.500 |
| Directory 2 | 10 | 1585.700 | 1704.450 | 1909.600 |
| Directory 3 | 10 | 1580.000 | 1673.800 | 1926.400 |
| Read and rehash warm image | 40 | 133.700 | 158.700 | 213.800 |
| Reorder, default and hash | 10 | 0.385 | 0.407 | 0.468 |
