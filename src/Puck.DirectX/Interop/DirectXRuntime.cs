using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.System.Com;

namespace Puck.DirectX.Interop;

/// <summary>
/// The Direct3D 12 runtime this process creates its devices from, chosen once, at the first device: the Agility SDK's
/// <c>D3D12Core.dll</c> when a build that opted into it placed one in the <c>D3D12</c> folder beside the executable, else
/// the operating system's own. Each choice is written once as a <c>[d3d12] runtime</c> line.
/// <para>
/// The Agility runtime is reached through a device factory (<c>ID3D12SDKConfiguration1::CreateDeviceFactory</c>), which
/// needs neither the <c>D3D12SDKVersion</c> and <c>D3D12SDKPath</c> executable exports a .NET apphost cannot carry nor
/// developer mode. A missing folder, a runtime too old to make a factory, or a factory that refuses the core leaves the
/// operating system's runtime, and the line says why: the fallback is the default build's path, since the Agility SDK is
/// an opt-in vendor package (decisions/runtime-and-delivery.md, vendor binaries).
/// </para>
/// <para>
/// Invariant: a device, the debug layer and DRED settings it was created under, and the root signatures created on it all
/// come from one runtime. Enforced here for creation and configuration, the only callers of
/// <c>D3D12CreateDevice</c> and <c>D3D12GetInterface</c> in the tree, and by <see cref="DirectXRootSignatures"/>, which
/// serializes through the device's own configuration interface.
/// </para>
/// </summary>
[SupportedOSPlatform("windows8.1")]
internal sealed unsafe class DirectXRuntime {
    /// <summary>The folder beside the executable an opt-in build places the Agility SDK's <c>D3D12Core.dll</c> and
    /// <c>d3d12SDKLayers.dll</c> in.</summary>
    public const string AgilityFolder = "D3D12";
    /// <summary>The folder beside the executable a development build places the redistributed <c>d3d10warp.dll</c> in.
    /// It must not be the executable's own folder: a redistributed WARP refuses to load from there (its initialization
    /// fails, and the device creation that loaded it by name reports <c>DXGI_ERROR_UNSUPPORTED</c>).</summary>
    public const string WarpFolder = "WARP";

    private const string WarpLibrary = "d3d10warp.dll";

    private static readonly Lazy<DirectXRuntime> Chosen = new(valueFactory: Resolve, mode: LazyThreadSafetyMode.ExecutionAndPublication);
    // The redistributed WARP's full path once loaded, or empty when there is none; loaded at most once per process.
    private static readonly Lazy<string> RedistributedWarp = new(valueFactory: LoadWarp, mode: LazyThreadSafetyMode.ExecutionAndPublication);
    private static int WarpReported;

    // The Agility runtime's factory, held for the process's life as the runtime's own loader holds the operating
    // system's; null when devices come from the operating system's runtime.
    private readonly ID3D12DeviceFactory* m_factory;

    private DirectXRuntime(ID3D12DeviceFactory* factory, string description, string identity) {
        m_factory = factory;
        Description = description;
        Identity = identity;
    }

    /// <summary>Gets the process's runtime, choosing it and writing its line on first use.</summary>
    public static DirectXRuntime Current => Chosen.Value;
    /// <summary>Gets what the runtime is, as its <c>[d3d12] runtime</c> line spells it: <c>agility 1.621 from
    /// &lt;folder&gt;</c>, or <c>os &lt;version&gt; (&lt;why&gt;)</c>.</summary>
    public string Description { get; }
    /// <summary>Gets which runtime this is and its version, without the folder or the reason a fallback happened:
    /// <c>agility 1.621</c>, or <c>os 10.0.26100.7019</c> (the system's <c>D3D12Core.dll</c> file version, <c>absent</c>
    /// when the system has none). It is the runtime every device of the process is created from, so it names what
    /// anything a device's runtime serializes (a pipeline library) is valid under
    /// (<see cref="GpuDeviceIdentity.Runtime"/>).</summary>
    public string Identity { get; }

    /// <summary>Creates a device on an adapter from this runtime.</summary>
    /// <param name="adapter">The DXGI adapter.</param>
    /// <param name="minimumFeatureLevel">The minimum feature level the device must support.</param>
    /// <param name="device">The created device, owned by the caller; null on failure.</param>
    /// <returns>The creation's result.</returns>
    public HRESULT CreateDevice(IUnknown* adapter, D3D_FEATURE_LEVEL minimumFeatureLevel, out ID3D12Device* device) {
        if (m_factory is null) {
            return PInvoke.D3D12CreateDevice(
                MinimumFeatureLevel: minimumFeatureLevel,
                pAdapter: adapter,
                ppDevice: out device
            );
        }

        var iid = ID3D12Device.IID_Guid;
        void* created = null;

        device = null;
        try {
            m_factory->CreateDevice(adapter: adapter, FeatureLevel: minimumFeatureLevel, riid: &iid, ppvDevice: &created);
        } catch (COMException exception) {
            return ((HRESULT)exception.HResult);
        }

        device = ((ID3D12Device*)created);
        return default;
    }
    /// <summary>Gets one of the runtime's process-wide configuration interfaces, read at device creation: the debug
    /// layer (<c>CLSID_D3D12Debug</c>, <c>ID3D12Debug</c>) or DRED's settings
    /// (<c>CLSID_D3D12DeviceRemovedExtendedData</c>, <c>ID3D12DeviceRemovedExtendedDataSettings1</c>). The Agility
    /// runtime answers from its factory, so the settings reach the devices it creates; the operating system's from
    /// <c>D3D12GetInterface</c>.</summary>
    /// <typeparam name="T">The interface asked for.</typeparam>
    /// <param name="clsid">The configuration's class.</param>
    /// <param name="configuration">The interface, owned by the caller; null when the runtime has none.</param>
    /// <returns>Whether the runtime gave the interface. A runtime without the class, such as one whose debug layers are
    /// not installed, gives none.</returns>
    public bool TryGetConfiguration<T>(in Guid clsid, out T* configuration) where T : unmanaged, IComIID {
        var iid = T.Guid;
        var id = clsid;
        void* answer = null;
        var answered = ((m_factory is null)
            ? GetGlobalConfiguration(clsid: &id, iid: &iid, answer: &answer)
            : GetFactoryConfiguration(factory: m_factory, clsid: &id, iid: &iid, answer: &answer));

        configuration = ((answered && (answer is not null)) ? ((T*)answer) : null);
        return (configuration is not null);
    }

    /// <summary>Loads the redistributed WARP that a development build places in <see cref="WarpFolder"/>, by its full
    /// path and at most once, before the first software device is created; the runtime then uses the loaded module in
    /// place of the system's. Neither the operating system's runtime nor the Agility runtime finds the folder alone.
    /// Absent, the system's WARP is used.</summary>
    public static void PrepareWarp() => _ = RedistributedWarp.Value;
    /// <summary>Writes, once per process, which WARP serves the software devices: the module named
    /// <c>d3d10warp.dll</c> the process has loaded once a software device exists.</summary>
    public static void ReportWarp() {
        if (Interlocked.Exchange(location1: ref WarpReported, value: 1) != 0) {
            return;
        }

        var loaded = new List<string>();

        foreach (ProcessModule module in Process.GetCurrentProcess().Modules) {
            if (string.Equals(a: module.ModuleName, b: WarpLibrary, comparisonType: StringComparison.OrdinalIgnoreCase)) {
                loaded.Add(item: $"{VersionOf(path: module.FileName)} from {module.FileName}");
            }
        }

        var redistributed = RedistributedWarp.Value;

        Write(line: $"[d3d12] warp {((loaded.Count == 0) ? "not loaded" : string.Join(separator: "; ", values: loaded))}{((redistributed.Length == 0) ? " (no redistributed WARP beside the executable)" : string.Empty)}");
    }

    private static DirectXRuntime Resolve() {
        var runtime = Choose();

        Write(line: $"[d3d12] runtime {runtime.Description}");
        return runtime;
    }
    private static DirectXRuntime Choose() {
        var folder = Path.Join(path1: AppContext.BaseDirectory, path2: AgilityFolder);
        var core = Path.Join(path1: folder, path2: "D3D12Core.dll");

        if (!File.Exists(path: core)) {
            return OperatingSystemRuntime(reason: $"no Agility SDK in {AgilityFolder}{Path.DirectorySeparatorChar} beside the executable");
        }

        // An Agility core's file version is 1.<SDK version>; the factory refuses any other version for it.
        var sdkVersion = ((uint)FileVersionInfo.GetVersionInfo(fileName: core).FileMinorPart);
        // The path is ANSI and resolves against the process's executable. Beside an apphost the relative spelling names
        // the folder without encoding the install path; any other host (dotnet <dll>) names it in full.
        var path = (IsExecutableFolder(folder: AppContext.BaseDirectory)
            ? $".\\{AgilityFolder}\\"
            : $"{folder}\\");
        var clsid = PInvoke.CLSID_D3D12SDKConfiguration;
        var configurationIid = ID3D12SDKConfiguration1.IID_Guid;
        var factoryIid = ID3D12DeviceFactory.IID_Guid;
        void* configuration = null;
        void* factory = null;
        HRESULT result;

        try {
            result = PInvoke.D3D12GetInterface(rclsid: &clsid, riid: &configurationIid, ppvDebug: &configuration);
        } catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException) {
            return OperatingSystemRuntime(reason: "this Windows has no D3D12GetInterface, so it cannot load an Agility SDK");
        }

        if (result.Failed || (configuration is null)) {
            return OperatingSystemRuntime(reason: $"this Windows makes no device factory (D3D12GetInterface 0x{result.Value:X8})");
        }

        var pathBytes = System.Text.Encoding.Latin1.GetBytes(s: $"{path}\0");

        try {
            fixed (byte* pathPointer = pathBytes) {
                ((ID3D12SDKConfiguration1*)configuration)->CreateDeviceFactory(
                    SDKVersion: sdkVersion,
                    SDKPath: new PCSTR(value: pathPointer),
                    riid: &factoryIid,
                    ppvFactory: &factory
                );
            }
        } catch (COMException exception) {
            result = ((HRESULT)exception.HResult);
        } finally {
            _ = ((IUnknown*)configuration)->Release();
        }

        if (result.Failed || (factory is null)) {
            return OperatingSystemRuntime(reason: $"the device factory refused the Agility SDK {sdkVersion} in {folder}: 0x{result.Value:X8}");
        }

        return new DirectXRuntime(
            description: $"agility 1.{sdkVersion} from {folder}",
            factory: ((ID3D12DeviceFactory*)factory),
            identity: $"agility 1.{sdkVersion}"
        );
    }
    private static DirectXRuntime OperatingSystemRuntime(string reason) {
        var core = Path.Join(path1: Environment.SystemDirectory, path2: "D3D12Core.dll");

        return new(
            description: $"os {VersionOf(path: core)} ({reason})",
            factory: null,
            identity: $"os {NumericVersionOf(path: core)}"
        );
    }
    private static bool GetGlobalConfiguration(Guid* clsid, Guid* iid, void** answer) {
        try {
            return PInvoke.D3D12GetInterface(rclsid: clsid, riid: iid, ppvDebug: answer).Succeeded;
        } catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException) {
            // No Direct3D 12 runtime at all: the device creation that follows reports it as unavailable.
            return false;
        }
    }
    // CsWin32's struct methods throw a COMException for a failing HRESULT.
    private static bool GetFactoryConfiguration(ID3D12DeviceFactory* factory, Guid* clsid, Guid* iid, void** answer) {
        try {
            factory->GetConfigurationInterface(clsid: clsid, iid: iid, ppv: answer);
            return true;
        } catch (COMException) {
            return false;
        }
    }
    private static bool IsExecutableFolder(string folder) =>
        (Path.GetDirectoryName(path: Environment.ProcessPath) is { } executable)
        && string.Equals(
            a: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: executable)),
            b: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: folder)),
            comparisonType: StringComparison.OrdinalIgnoreCase
        );
    private static string LoadWarp() {
        var path = Path.Join(path1: AppContext.BaseDirectory, path2: WarpFolder, path3: WarpLibrary);

        if (!File.Exists(path: path)) {
            return string.Empty;
        }

        if (!NativeLibrary.TryLoad(libraryPath: path, handle: out _)) {
            Write(line: $"[d3d12] warp: the redistributed WARP at {path} did not load; software devices use the system's");
            return string.Empty;
        }

        return path;
    }
    // The file's four numeric version parts, without the build-label text a FileVersion string may carry after them.
    private static string NumericVersionOf(string path) {
        if (!File.Exists(path: path)) {
            return "absent";
        }

        var version = FileVersionInfo.GetVersionInfo(fileName: path);

        return $"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}.{version.FilePrivatePart}";
    }
    private static string VersionOf(string path) =>
        (File.Exists(path: path) ? (FileVersionInfo.GetVersionInfo(fileName: path).FileVersion ?? "unversioned") : "absent");
    private static void Write(string line) =>
        EngineDiagnostics.For(source: "Puck.DirectX")?.WriteLine(value: line);
}
