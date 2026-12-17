using Puck.Assets;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary>The two scripts a channel offers beside its manifest, so a person installs with one short line: each downloads
/// the platform's installer by its content pin, checks it and runs it. Whom the installer may trust is written into the
/// script: nothing for the official channel, whose key the installer carries, and the channel's own key fingerprint for
/// any other.</summary>
public static class InstallScripts {
    /// <summary>The script a Linux machine runs.</summary>
    public const string Shell = "install.sh";
    /// <summary>The script a Windows machine runs.</summary>
    public const string PowerShell = "install.ps1";

    /// <summary>Returns the line a person types on Linux.</summary>
    /// <param name="address">The channel tree's address.</param>
    /// <param name="channel">The channel.</param>
    /// <returns>The line.</returns>
    public static string ShellLine(string address, string channel) => $"curl -fsSL {address}/{channel}/{Shell} | sh";
    /// <summary>Returns the line a person types in PowerShell on Windows.</summary>
    /// <param name="address">The channel tree's address.</param>
    /// <param name="channel">The channel.</param>
    /// <returns>The line.</returns>
    public static string PowerShellLine(string address, string channel) => $"irm {address}/{channel}/{PowerShell} | iex";
    /// <summary>Writes one of the scripts for a signed release.</summary>
    /// <param name="name"><see cref="Shell"/> or <see cref="PowerShell"/>.</param>
    /// <param name="manifest">The release.</param>
    /// <param name="address">The address the tree is read at.</param>
    /// <param name="anchor">The channel's root key.</param>
    /// <param name="official">The official release, whose channel needs no key named.</param>
    /// <returns>The script, or <see langword="null"/> when the release has no installer for that platform.</returns>
    public static string? Write(string name, ReleaseManifest manifest, string address, ReleaseTrustAnchor anchor, OfficialRelease official) {
        ArgumentNullException.ThrowIfNull(argument: anchor);
        ArgumentNullException.ThrowIfNull(argument: manifest);
        ArgumentNullException.ThrowIfNull(argument: official);
        var rid = ((name == Shell) ? "linux-x64" : "win-x64");
        var installer = PlayerRelease.LauncherFile(name: "Puck.Launcher.Setup", rid: rid);

        if (manifest.Payloads.FirstOrDefault(predicate: payload => (payload.Rid == rid))?.Files.FirstOrDefault(predicate: file => (file.Path == installer)) is not { Packed: null } setup) { return null; }

        var pin = ContentPin.Parse(text: setup.Hash);
        var arguments = (((address == official.Source) && (manifest.Channel == official.Channel))
            ? string.Empty
            : $" {address} --channel {manifest.Channel} --trust {anchor.Domain}{(ChannelSubscription.IsPlainHttp(source: address) ? " --test" : string.Empty)}");
        var url = $"{address}/{ContentAddressedStore.ObjectRelativePath(pin: pin)}";
        var megabytes = (setup.Size / 1_000_000L);
        var text = ((name == Shell)
            ? $$"""
                #!/bin/sh
                # Installs Puck {{manifest.Version}} from {{address}} ({{manifest.Channel}}). Arguments after `sh -s --` reach the installer.
                set -eu
                folder="${XDG_CACHE_HOME:-$HOME/.cache}"
                mkdir -p "$folder"
                setup="$(mktemp "$folder/puck-setup.XXXXXX")"
                trap 'rm -f "$setup"' EXIT
                echo "Downloading the Puck installer ({{megabytes}} MB)..."
                if command -v curl >/dev/null; then curl -fL --progress-bar --retry 8 --retry-all-errors -o "$setup" "{{url}}"; else wget -O "$setup" "{{url}}"; fi
                echo "{{pin.Hex}}  $setup" | sha256sum -c - >/dev/null || { echo "The installer arrived damaged; nothing was installed. Run the line again." >&2; exit 1; }
                chmod +x "$setup"
                "$setup"{{arguments}} "$@"
                """
            : $$"""
                # Installs Puck {{manifest.Version}} from {{address}} ({{manifest.Channel}}).
                & {
                    $ErrorActionPreference = 'Stop'
                    $ProgressPreference = 'SilentlyContinue'
                    $setup = Join-Path ([IO.Path]::GetTempPath()) "puck-setup-$PID.exe"
                    try {
                        Write-Host 'Downloading the Puck installer ({{megabytes}} MB)...'
                        Invoke-WebRequest -UseBasicParsing '{{url}}' -OutFile $setup
                        if ((Get-FileHash $setup -Algorithm SHA256).Hash -ne '{{pin.Hex}}') { throw 'The installer arrived damaged; nothing was installed. Run the line again.' }
                        & $setup{{arguments}} @args
                    } finally { Remove-Item $setup -ErrorAction SilentlyContinue }
                } @args
                """);

        return (text.ReplaceLineEndings(replacementText: "\n") + "\n");
    }
}
