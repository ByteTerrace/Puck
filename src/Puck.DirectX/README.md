# Puck.DirectX

Puck.DirectX provides the low-level Direct3D 12 graphics backend substrate:
CsWin32 COM bindings, resource-barrier tracking, and the means to create a WARP software
device (`IDirectXDeviceApi.CreateWarpDevice`), which tests and a World run with
`--software-gpu` (`GpuDeviceOptions.Software`, through `DirectXWarpDeviceApi`) ask for:
no path falls back to it unasked. Every device comes from one runtime per process
(`DirectXRuntime`): the Agility SDK's when an opt-in build placed it in `D3D12/`, else
the operating system's, and a development build's software devices run on the
redistributed WARP in `WARP/` ([the runtime](../../docs/rendering/directx.md#the-runtime)).

`DirectXGpuTimestampFactory` provides optional pass timestamp heaps. Queue
frequency and heap creation use `DirectXCommandCalls` so device removal follows
the same neutral recovery path as other resources. Pools are named and released
through their owning frame slots.

## Documentation

- [Direct3D 12 backend substrate](https://github.com/ByteTerrace/Puck/blob/main/docs/rendering/directx.md) — CsWin32 interop, device APIs, and neutral GPU contract implementations.
- [Engine manual](https://github.com/ByteTerrace/Puck/blob/main/docs/README.md) — setup, architecture, and related libraries.
- [Development and verification](https://github.com/ByteTerrace/Puck/blob/main/tests/Puck.Parity/README.md).
- [License](https://github.com/ByteTerrace/Puck/blob/main/LICENSE.md): Apache 2.0.
