using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.DirectX.Interfaces;
using Puck.DirectX.Interop;
using Puck.DirectX.Messages;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.System.Com;

namespace Puck.DirectX.Apis;

/// <summary>
/// The native implementation of <see cref="IDirectXDeviceApi"/>: it locates the target adapter through DXGI and creates
/// the device from the process's Direct3D 12 runtime, the Agility SDK's when the build carries it in a <c>D3D12</c>
/// folder beside the executable, else the operating system's.
/// </summary>
[OpensGpuDevice]
[SupportedOSPlatform("windows8.1")]
public sealed unsafe class DirectXNativeDeviceApi : IDirectXDeviceApi {
    // Every device comes from the process's one runtime (DirectXRuntime): the Agility SDK's when the build carries it,
    // else the operating system's.
    private static DirectXDevice CreateDevice(IUnknown* adapter, DirectXFeatureLevel minimumFeatureLevel) {
        var result = DirectXRuntime.Current.CreateDevice(
            adapter: adapter,
            device: out var device,
            minimumFeatureLevel: ((D3D_FEATURE_LEVEL)minimumFeatureLevel)
        );

        result.ThrowIfFailed(operation: "D3D12CreateDevice");
        return new DirectXDevice(
            deviceHandle: ((nint)device),
            featureLevel: minimumFeatureLevel
        );
    }
    // Returns an owned adapter pointer the caller must Release, or null if no adapter is selected by the LUID
    // (DirectXAdapterDescription.IsSelectedBy); every adapter enumerated is described into `seen`.
    private static IDXGIAdapter1* FindAdapter(IDXGIFactory4* factory, long adapterLuid, List<DirectXAdapterDescription> seen) {
        for (var index = 0U; ; index++) {
            IDXGIAdapter1* adapter = null;
            var result = factory->EnumAdapters1(
                Adapter: index,
                ppAdapter: &adapter
            );

            if (HRESULT.DXGI_ERROR_NOT_FOUND == result) {
                return null;
            }

            result.ThrowIfFailed(operation: "IDXGIFactory4::EnumAdapters1");

            var description = adapter->GetDesc1();
            var described = DirectXNativeAdapterApi.Describe(description: in description);

            seen.Add(item: described);
            if (described.IsSelectedBy(adapterLuid: adapterLuid)) {
                return adapter;
            }

            _ = adapter->Release();
        }
    }

    /// <inheritdoc/>
    public DirectXDevice CreateDevice(long adapterLuid, DirectXFeatureLevel minimumFeatureLevel) {
        var factory = DxgiInterop.CreateFactory();

        try {
            var seen = new List<DirectXAdapterDescription>();
            var adapter = FindAdapter(
                adapterLuid: adapterLuid,
                factory: factory,
                seen: seen
            );

            if (adapter is null) {
                var adapters = string.Join(separator: ", ", values: seen.Select(selector: static description =>
                    $"{description.Description} (0x{description.AdapterLuid:X16}{(description.IsSoftware ? ", software" : "")})"));

                if (0L == adapterLuid) {
                    throw new InvalidOperationException(message: $"No hardware DXGI adapter is enumerated in this process; it sees {((seen.Count == 0) ? "none" : adapters)}.");
                }

                throw new ArgumentException(
                    message: $"No DXGI adapter was found with LUID 0x{adapterLuid:X16}; this process sees {((seen.Count == 0) ? "none" : adapters)}.",
                    paramName: nameof(adapterLuid)
                );
            }

            try {
                return CreateDevice(
                    adapter: ((IUnknown*)adapter),
                    minimumFeatureLevel: minimumFeatureLevel
                );
            } finally {
                _ = adapter->Release();
            }
        } finally {
            _ = factory->Release();
        }
    }
    /// <inheritdoc/>
    /// <remarks>A development build's redistributed WARP (<c>WARP/d3d10warp.dll</c> beside the executable) is loaded
    /// first, so the device runs on it rather than the system's; which one served is written once as a
    /// <c>[d3d12] warp</c> line.</remarks>
    public DirectXDevice CreateWarpDevice(DirectXFeatureLevel minimumFeatureLevel) {
        DirectXRuntime.PrepareWarp();

        var factory = DxgiInterop.CreateFactory();

        try {
            factory->EnumWarpAdapter(ppvAdapter: out IDXGIAdapter1* adapter);

            try {
                var device = CreateDevice(
                    adapter: ((IUnknown*)adapter),
                    minimumFeatureLevel: minimumFeatureLevel
                );

                DirectXRuntime.ReportWarp();
                return device;
            } finally {
                _ = adapter->Release();
            }
        } finally {
            _ = factory->Release();
        }
    }
    /// <inheritdoc/>
    public long GetAdapterLuid(nint deviceHandle) {
        if (0 == deviceHandle) {
            throw new ArgumentException(
                message: "Direct3D 12 device handle must be non-zero.",
                paramName: nameof(deviceHandle)
            );
        }

        // GetAdapterLuid reports the LUID of the adapter the device was created on; packing it the same way as a DXGI
        // adapter description yields a value directly comparable to a Vulkan physical device's reported LUID. Like the
        // descriptor-handle getters it returns a struct by value through the hidden-pointer x64 COM ABI the CsWin32
        // wrapper omits, so invoke the vtable slot directly with the return-by-pointer signature.
        var device = ((ID3D12Device*)deviceHandle);
        var vtable = *((void***)device);
        LUID luid;

        ((delegate* unmanaged[Stdcall]<ID3D12Device*, LUID*, void>)vtable[DirectXConstants.GetAdapterLuidSlot])(
            device,
            &luid
        );

        return GpuAdapterLuid.Pack(highPart: luid.HighPart, lowPart: luid.LowPart);
    }
    /// <inheritdoc/>
    public GpuDeviceIdentity GetDeviceIdentity(nint deviceHandle) =>
        ReadAdapter(
            deviceHandle: deviceHandle,
            read: &ReadIdentity
        );
    /// <inheritdoc/>
    public GpuDeviceCapabilities GetDeviceCapabilities(nint deviceHandle) {
        if (0 == deviceHandle) {
            throw new ArgumentException(
                message: "Direct3D 12 device handle must be non-zero.",
                paramName: nameof(deviceHandle)
            );
        }

        var device = ((IUnknown*)deviceHandle);
        var residencyPriority = device->QueryInterface(ppvObject: out ID3D12Device1* device1).Succeeded;
        var enqueueMakeResident = device->QueryInterface(ppvObject: out ID3D12Device3* device3).Succeeded;

        ID3D12Device5* device5 = null;
        var raytracingInterfaces = (OperatingSystem.IsWindowsVersionAtLeast(major: 10, minor: 0, build: 17763) && device->QueryInterface(ppvObject: out device5).Succeeded);

        if (residencyPriority) { _ = ((IUnknown*)device1)->Release(); }
        if (enqueueMakeResident) { _ = ((IUnknown*)device3)->Release(); }
        if (raytracingInterfaces) { _ = ((IUnknown*)device5)->Release(); }

        return DirectXFeatureReads.Capabilities(
            enqueueMakeResident: enqueueMakeResident,
            raytracingInterfaces: raytracingInterfaces,
            residencyPriority: residencyPriority,
            support: new DirectXDeviceFeatureSupport(device: ((ID3D12Device*)deviceHandle))
        );
    }
    /// <inheritdoc/>
    public GpuMemoryProfile GetMemoryProfile(nint deviceHandle) =>
        ReadAdapter(
            deviceHandle: deviceHandle,
            read: &ReadMemoryProfile
        );

    /// <inheritdoc/>
    public nint OpenAdapter(nint deviceHandle) =>
        ReadAdapter(
            deviceHandle: deviceHandle,
            read: &QueryAdapter3
        );

    // Opens the DXGI adapter the device was created on, found by the device's LUID, and runs read over it and the
    // device, releasing the adapter and its factory after.
    private T ReadAdapter<T>(nint deviceHandle, delegate*<IDXGIAdapter1*, ID3D12Device*, T> read) {
        var adapterLuid = GetAdapterLuid(deviceHandle: deviceHandle);
        var factory = DxgiInterop.CreateFactory();

        try {
            var adapter = FindAdapter(
                adapterLuid: adapterLuid,
                factory: factory,
                seen: []
            );

            if (adapter is null) {
                throw new ArgumentException(
                    message: $"No DXGI adapter was found with the device's LUID 0x{adapterLuid:X16}.",
                    paramName: nameof(deviceHandle)
                );
            }

            try {
                return read(
                    adapter,
                    ((ID3D12Device*)deviceHandle)
                );
            } finally {
                _ = adapter->Release();
            }
        } finally {
            _ = factory->Release();
        }
    }
    private static GpuDeviceIdentity ReadIdentity(IDXGIAdapter1* adapter, ID3D12Device* device) {
        var description = adapter->GetDesc1();
        var driverVersion = 0UL;

        // CsWin32's friendly overload throws on a failing HRESULT; an adapter that will not report its user-mode
        // driver version reports zero rather than failing the identity.
        try {
            var deviceIid = IDXGIDevice.IID_Guid;

            adapter->CheckInterfaceSupport(
                InterfaceName: in deviceIid,
                pUMDVersion: out var umdVersion
            );
            driverVersion = unchecked((ulong)umdVersion);
        } catch (COMException) {
            driverVersion = 0UL;
        }

        return new GpuDeviceIdentity(
            AdapterName: description.Description.ToString(),
            ApiVersion: DirectXFeatureReads.MaxFeatureLevel(support: new DirectXDeviceFeatureSupport(device: device)),
            Backend: "directx",
            DeviceId: description.DeviceId,
            DriverVersion: ((driverVersion == 0UL)
                ? string.Empty
                : GpuDeviceIdentity.FormatDirectXDriverVersion(version: driverVersion)
            ),
            DriverVersionRaw: driverVersion,
            Runtime: DirectXRuntime.Current.Identity,
            VendorId: description.VendorId
        );
    }
    // The adapter's IDXGIAdapter3, a reference of its own that outlives ReadAdapter's release of the IDXGIAdapter1.
    private static nint QueryAdapter3(IDXGIAdapter1* adapter, ID3D12Device* device) {
        var iid = IDXGIAdapter3.IID_Guid;
        void* adapter3 = null;
        var result = ((IUnknown*)adapter)->QueryInterface(riid: &iid, ppvObject: &adapter3);

        if (result.Failed || (adapter3 is null)) {
            throw new DirectXException(operation: "IDXGIAdapter1::QueryInterface(IDXGIAdapter3)", result: result.Value);
        }

        return ((nint)adapter3);
    }
    private static GpuMemoryProfile ReadMemoryProfile(IDXGIAdapter1* adapter, ID3D12Device* device) {
        var description = adapter->GetDesc1();

        return DirectXFeatureReads.MemoryProfile(
            adapter: in description,
            support: new DirectXDeviceFeatureSupport(device: device)
        );
    }
}
