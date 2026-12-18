# Puck.SdfVm.Tests

This xUnit v3 suite checks SDF view and camera laws, curve paths, pack
environment behavior, the engine's declared buffer transitions, and
deterministic follower helpers in `Puck.SdfVm`.
These tests exercise CPU-side contracts and packed data; GPU parity and live
world rendering use the rendering workflow.

The temporal rig owns both residencies for its lifetime. Selecting the other
view leaves the first residency alive until teardown, when the rig releases
both and drains device retirement. The crossing law checks that no model buffer
remains live.

Mesh scans read the planes through a hold for the duration of the loop.
The test extensions in `SdfMeshPlanes` copy a whole plane on each access.
Use them when the copy has to outlive a hold. The large cluster law bounds
allocations while checking every corner and seam.

`SdfWorkDetailLawTests` holds sky and shadow labels to the packed detail row
address and checks that sky evaluations, hashes and texture loads count beside
their kernel operations. Device execution remains with the GPU counter gates.

The follower camera and sampled-field laws close a private job pool's pacer
window to delay volume preparation and mesh readback. The former stages the
prepared volume before reading observers. The latter waits for its jobs
between driven frames while continuing to republish the field on every frame.

## Verification

```powershell
dotnet test tests/Puck.SdfVm.Tests/Puck.SdfVm.Tests.csproj -c Release
```

## Documentation

📚 [Rendering](../../docs/rendering/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
