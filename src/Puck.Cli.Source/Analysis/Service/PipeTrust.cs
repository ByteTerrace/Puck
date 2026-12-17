using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

using Microsoft.Win32.SafeHandles;

namespace Puck.Cli.Analysis;

/// <summary>
/// Who may speak to a checkout's service, and how far each end trusts the other. Whoever may read the checkout may ask
/// about it, so a sandboxed agent that can open the sources can reach the service. But reading a checkout's projects runs
/// what its project files say, so a client with fewer rights than the service never makes it do that; and a client never
/// takes an answer from a process with fewer rights than its own.
/// </summary>
public static partial class PipeTrust {
    private const int KernelObject = 6;
    private const uint LabelSecurityInformation = 0x10;
    private const int TokenIntegrityLevel = 25;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;

    [LibraryImport(libraryName: "advapi32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);
    [LibraryImport(libraryName: "advapi32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool OpenThreadToken(nint thread, uint access, [MarshalAs(unmanagedType: UnmanagedType.Bool)] bool openAsSelf, out SafeAccessTokenHandle token);
    [LibraryImport(libraryName: "advapi32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(SafeAccessTokenHandle token, int kind, void* information, int length, out int needed);
    [LibraryImport(libraryName: "advapi32.dll")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool IsTokenRestricted(SafeAccessTokenHandle token);
    [LibraryImport(libraryName: "advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptor(string text, uint revision, out nint descriptor, nint length);
    [LibraryImport(libraryName: "advapi32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool GetSecurityDescriptorSacl(nint descriptor, [MarshalAs(unmanagedType: UnmanagedType.Bool)] out bool isPresent, out nint list, [MarshalAs(unmanagedType: UnmanagedType.Bool)] out bool isDefaulted);
    [LibraryImport(libraryName: "advapi32.dll")]
    private static partial int SetSecurityInfo(SafePipeHandle handle, int kind, uint information, nint owner, nint group, nint access, nint audit);
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nint LocalFree(nint memory);
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nint GetCurrentProcess();
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nint GetCurrentThread();
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(unmanagedType: UnmanagedType.Bool)] bool inherit, uint processId);

    // What a token may do beside its user: its integrity, and whether it carries a list that narrows every access.
    private readonly record struct Rights(string User, int Integrity, bool Restricted) {
        public bool AtLeast(Rights other) => ((User == other.User) && (Integrity >= other.Integrity) && (!Restricted || other.Restricted));
    }

    /// <summary>Gets whether this process runs with less than its user's ordinary rights, as a sandboxed agent's does. A
    /// service it started would have no more, so it starts none.</summary>
    public static bool Confined => (OperatingSystem.IsWindows() && (Own() is not { Restricted: false, Integrity: >= 0x2000 }));

    /// <summary>Opens one end for the next client.</summary>
    /// <param name="name">The pipe's name.</param>
    /// <param name="root">The checkout, whose readers are admitted.</param>
    /// <param name="first">Whether this must be the pipe's first end: a service finds out so that another runs.</param>
    /// <exception cref="IOException">The pipe exists and <paramref name="first"/> is on.</exception>
    /// <exception cref="UnauthorizedAccessException">As for <see cref="IOException"/>, or another user owns the name.</exception>
    public static NamedPipeServerStream Listen(string name, string root, bool first) {
        var options = (PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None));

        if (!OperatingSystem.IsWindows()) {
            return new NamedPipeServerStream(direction: PipeDirection.InOut, maxNumberOfServerInstances: NamedPipeServerStream.MaxAllowedServerInstances, options: (options | PipeOptions.CurrentUserOnly), pipeName: name, transmissionMode: PipeTransmissionMode.Byte);
        }
        var pipe = NamedPipeServerStreamAcl.Create(additionalAccessRights: (first ? PipeAccessRights.TakeOwnership : default), direction: PipeDirection.InOut, inBufferSize: 0, maxNumberOfServerInstances: NamedPipeServerStream.MaxAllowedServerInstances, options: options, outBufferSize: 0, pipeName: name, pipeSecurity: ReadersOf(root: root), transmissionMode: PipeTransmissionMode.Byte);

        try {
            // Every end is of the one pipe the first made, and shares its label.
            if (first) { AdmitLowIntegrity(pipe: pipe.SafePipeHandle); }
            return pipe;
        } catch {
            pipe.Dispose();
            throw;
        }
    }
    /// <summary>Makes a client's end.</summary>
    public static NamedPipeClientStream Connect(string name) => (OperatingSystem.IsWindows()
        // Reading and writing alone: asking for more would need the right to serve the pipe, which only its owner has. The
        // service may look at who asks, never act as them.
        ? new NamedPipeClientStream(desiredAccessRights: PipeAccessRights.ReadWrite, impersonationLevel: TokenImpersonationLevel.Identification, inheritability: HandleInheritability.None, options: PipeOptions.Asynchronous, pipeName: name, serverName: ".")
        : new NamedPipeClientStream(direction: PipeDirection.InOut, options: (PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly), pipeName: name, serverName: "."));
    /// <summary>Whether a connected client has the service's own rights, so that the service may build for it.</summary>
    public static bool MayBuild(NamedPipeServerStream pipe) {
        if (!OperatingSystem.IsWindows()) { return true; }
        return ((ClientOf(pipe: pipe) is { } rights) && (Own() is { } own) && rights.AtLeast(other: own));
    }
    /// <summary>Whether the process serving a connected pipe has at least this one's rights.</summary>
    public static bool IsTrusted(NamedPipeClientStream pipe) {
        if (!OperatingSystem.IsWindows()) { return true; }
        // A confined client may not see the process, and has no more to lose to it than the sources it already reads.
        if (Confined) { return true; }
        if (!GetNamedPipeServerProcessId(pipe: pipe.SafePipeHandle, processId: out var id)) { return false; }
        using var process = OpenProcess(access: ProcessQueryLimitedInformation, inherit: false, processId: id);

        if (process.IsInvalid || !OpenProcessToken(access: TokenQuery, process: process.DangerousGetHandle(), token: out var token)) { return false; }
        using (token) { return (Of(token: token).AtLeast(other: Own()!.Value)); }
    }

    // A process at low integrity may read what its user may, but by default writes to nothing above itself, and asking is
    // writing. The label admits it; the pipe's access rules still decide who it is.
    [SupportedOSPlatform("windows")]
    private static void AdmitLowIntegrity(SafePipeHandle pipe) {
        if (!ConvertStringSecurityDescriptor(descriptor: out var descriptor, length: 0, revision: 1, text: "S:(ML;;NW;;;LW)")) { throw new IOException(message: $"the pipe's label could not be made: {new System.ComponentModel.Win32Exception().Message}"); }
        try {
            var error = (GetSecurityDescriptorSacl(descriptor: descriptor, isDefaulted: out _, isPresent: out _, list: out var label)
                ? SetSecurityInfo(access: 0, audit: label, group: 0, handle: pipe, information: LabelSecurityInformation, kind: KernelObject, owner: 0)
                : Marshal.GetLastPInvokeError());

            if (error != 0) { throw new IOException(message: $"the pipe could not be labelled: {new System.ComponentModel.Win32Exception(error: error).Message}"); }
        } finally {
            _ = LocalFree(memory: descriptor);
        }
    }
    // Whoever may read the checkout's directory may ask; only its service's user may serve.
    [SupportedOSPlatform("windows")]
    private static PipeSecurity ReadersOf(string root) {
        var security = new PipeSecurity();

        foreach (FileSystemAccessRule rule in new DirectoryInfo(path: root).GetAccessControl(includeSections: AccessControlSections.Access).GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier))) {
            if (((rule.PropagationFlags & PropagationFlags.InheritOnly) == 0) && ((rule.FileSystemRights & FileSystemRights.ReadData) != 0)) {
                security.AddAccessRule(rule: new PipeAccessRule(identity: rule.IdentityReference, rights: PipeAccessRights.ReadWrite, type: rule.AccessControlType));
            }
        }
        security.AddAccessRule(rule: new PipeAccessRule(identity: WindowsIdentity.GetCurrent().User!, rights: PipeAccessRights.FullControl, type: AccessControlType.Allow));
        return security;
    }
    [SupportedOSPlatform("windows")]
    private static Rights? ClientOf(NamedPipeServerStream pipe) {
        Rights? client = null;

        try {
            pipe.RunAsClient(impersonationWorker: () => client = Impersonated());
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException) {
            // It left, or does not let itself be looked at.
        }
        return client;

        static Rights? Impersonated() {
            if (!OpenThreadToken(access: TokenQuery, openAsSelf: true, thread: GetCurrentThread(), token: out var token)) { return null; }
            using (token) { return Of(token: token); }
        }
    }
    [SupportedOSPlatform("windows")]
    private static Rights? Own() {
        if (!OpenProcessToken(access: TokenQuery, process: GetCurrentProcess(), token: out var token)) { return null; }
        using (token) { return Of(token: token); }
    }
    [SupportedOSPlatform("windows")]
    private static unsafe Rights Of(SafeAccessTokenHandle token) {
        // TOKEN_MANDATORY_LABEL: a pointer to the label's SID, whose last part is the level, then the SID itself.
        var buffer = stackalloc byte[128];
        var level = (GetTokenInformation(information: buffer, kind: TokenIntegrityLevel, length: 128, needed: out _, token: token)
            ? int.Parse(provider: System.Globalization.CultureInfo.InvariantCulture, s: new SecurityIdentifier(binaryForm: *(nint*)buffer).Value.Split(separator: '-')[^1])
            : 0);
        using var identity = new WindowsIdentity(userToken: token.DangerousGetHandle());

        return new Rights(Integrity: level, Restricted: IsTokenRestricted(token: token), User: (identity.User?.Value ?? string.Empty));
    }
}
