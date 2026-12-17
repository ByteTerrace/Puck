using Puck.Assets;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary>What a channel offers a person beside its manifest. A player downloads one file and opens it: the installer itself
/// on Windows, a desktop entry that fetches and runs it on Linux, both on one page. A tester or a machine without a
/// desktop types one line instead, which runs the same script the desktop entry does. Every way ends in the same
/// installer, fetched by its content pin; whom it may trust is said to it: nothing for the official channel, whose key it
/// carries, and the channel's own key fingerprint for any other.</summary>
/// <param name="Address">The address the channel tree is read at.</param>
/// <param name="Manifest">The signed release.</param>
/// <param name="Anchor">The channel's root key.</param>
public sealed record ChannelDownloads(string Address, ReleaseManifest Manifest, ReleaseTrustAnchor Anchor) {
    /// <summary>The page with the downloads.</summary>
    public const string Page = "index.html";
    /// <summary>The script a Linux machine runs.</summary>
    public const string Shell = "install.sh";
    /// <summary>The script a Windows machine runs.</summary>
    public const string PowerShell = "install.ps1";
    /// <summary>The file a person opens on Windows.</summary>
    public const string Windows = "Install-Puck.exe";
    /// <summary>The file a person opens on a Linux desktop.</summary>
    public const string Desktop = "Install-Puck.desktop";
    /// <summary>The same file for Firefox on Linux, which renames every download ending in <c>.desktop</c>: without an
    /// extension it keeps its name, and a desktop knows the file by its first line.</summary>
    public const string DesktopForFirefox = "Install-Puck";

    private bool IsOfficial => ((Address == OfficialRelease.Current.Source) && (Manifest.Channel == OfficialRelease.Current.Channel));
    private string Root => $"{Address}/{Manifest.Channel}";
    private string Name => (IsOfficial ? "Puck" : $"Puck ({Manifest.Channel}{(ChannelSubscription.IsPlainHttp(source: Address) ? ", a test" : string.Empty)})");

    /// <summary>Gets the line a tester types on Linux.</summary>
    public string ShellLine => LineOf(address: Address, channel: Manifest.Channel, script: Shell);
    /// <summary>Gets the line a tester types in PowerShell on Windows.</summary>
    public string PowerShellLine => LineOf(address: Address, channel: Manifest.Channel, script: PowerShell);

    /// <summary>Returns the line that runs one of a channel's scripts.</summary>
    /// <param name="address">The channel tree's address.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="script"><see cref="Shell"/> or <see cref="PowerShell"/>.</param>
    /// <returns>The line.</returns>
    public static string LineOf(string address, string channel, string script) => ((script == Shell) ? $"curl -fsSL {address}/{channel}/{Shell} | sh" : $"irm {address}/{channel}/{PowerShell} | iex");
    /// <summary>Returns the installer a platform's payload carries.</summary>
    /// <param name="rid">The platform.</param>
    /// <returns>The payload file, or <see langword="null"/> when the release carries none that can be fetched by its own
    /// pin.</returns>
    public ReleasePayloadFile? Installer(string rid) => Manifest.Payloads.FirstOrDefault(predicate: payload => (payload.Rid == rid))?.Files
        .FirstOrDefault(predicate: file => ((file.Path == PlayerRelease.LauncherFile(name: "Puck.Launcher.Setup", rid: rid)) && (file.Packed is null)));
    /// <summary>Returns what stands after an installer's last byte so that it installs this channel when it is opened.</summary>
    /// <returns>The bytes, none for the official channel.</returns>
    public byte[] InstallerTrailer() => (IsOfficial ? [] : new Puck.Launcher.Setup.SetupChannel(Address: Address, Channel: Manifest.Channel, Test: ChannelSubscription.IsPlainHttp(source: Address), Trust: Anchor.Domain).ToTrailer());
    /// <summary>Writes one of the text downloads.</summary>
    /// <param name="name">Its file name.</param>
    /// <returns>The text with its content type, or <see langword="null"/> for another name or a release that lacks the
    /// platform's installer.</returns>
    public (string Text, string ContentType)? Write(string name) => (name switch {
        Shell when (Installer(rid: "linux-x64") is { } setup) => (Lines(text: ShellScript(setup: setup)), "text/plain; charset=utf-8"),
        PowerShell when (Installer(rid: "win-x64") is { } setup) => (Lines(text: PowerShellScript(setup: setup)), "text/plain; charset=utf-8"),
        (Desktop or DesktopForFirefox) when (Installer(rid: "linux-x64") is not null) => (Lines(text: DesktopEntry()), "application/octet-stream"),
        Page => (Lines(text: PageText()), "text/html; charset=utf-8"),
        _ => null,
    });

    private static string Lines(string text) => (text.ReplaceLineEndings(replacementText: "\n") + "\n");
    private string Object(ReleasePayloadFile file) => $"{Address}/{ContentAddressedStore.ObjectRelativePath(pin: ContentPin.Parse(text: file.Hash))}";
    private string Arguments() => (IsOfficial ? string.Empty : $" {Address} --channel {Manifest.Channel} --trust {Anchor.Domain}{(ChannelSubscription.IsPlainHttp(source: Address) ? " --test" : string.Empty)}");
    private string ShellScript(ReleasePayloadFile setup) => $$"""
        #!/bin/sh
        # Installs Puck {{Manifest.Version}} from {{Address}} ({{Manifest.Channel}}). Arguments after `sh -s --` reach the installer.
        set -eu
        folder="${XDG_CACHE_HOME:-$HOME/.cache}"
        mkdir -p "$folder"
        setup="$(mktemp "$folder/puck-setup.XXXXXX")"
        trap 'rm -f "$setup"' EXIT
        url="{{Object(file: setup)}}"
        fetch() { if command -v curl >/dev/null; then curl -fL "$@" --retry 8 --retry-all-errors -o "$setup" "$url"; else wget -O "$setup" "$url"; fi; }
        case " $* " in
            *" --window "*)
                if command -v zenity >/dev/null; then
                    fetch -sS | zenity --progress --pulsate --auto-close --no-cancel --width=420 --title=Puck --text="Getting the installer"
                else fetch -sS; fi ;;
            *) echo "Getting the Puck installer ({{(setup.Size / 1_000_000L)}} MB)..."; fetch --progress-bar ;;
        esac
        if ! echo "{{ContentPin.Parse(text: setup.Hash).Hex}}  $setup" | sha256sum -c - >/dev/null 2>&1; then
            text="The installer did not arrive whole, so nothing was installed. Check the network and try again."
            echo "$text" >&2
            case " $* " in *" --window "*) zenity --error --width=420 --title=Puck --text="$text" || true ;; esac
            exit 1
        fi
        chmod +x "$setup"
        "$setup"{{Arguments()}} "$@"
        """;
    private string PowerShellScript(ReleasePayloadFile setup) => $$"""
        # Installs Puck {{Manifest.Version}} from {{Address}} ({{Manifest.Channel}}).
        & {
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            $setup = Join-Path ([IO.Path]::GetTempPath()) "puck-setup-$PID.exe"
            try {
                Write-Host 'Getting the Puck installer ({{(setup.Size / 1_000_000L)}} MB)...'
                Invoke-WebRequest -UseBasicParsing '{{Object(file: setup)}}' -OutFile $setup
                if ((Get-FileHash $setup -Algorithm SHA256).Hash -ne '{{ContentPin.Parse(text: setup.Hash).Hex}}') { throw 'The installer did not arrive whole, so nothing was installed. Run the line again.' }
                & $setup{{Arguments()}} @args
            } finally { Remove-Item $setup -ErrorAction SilentlyContinue }
        } @args
        """;
    // The shape EmuDeck's and Decky Loader's downloads have, without their terminal. The line holds no dollar sign, which a
    // desktop entry's own quoting would change.
    private string DesktopEntry() => $$"""
        [Desktop Entry]
        Type=Application
        Name=Install {{Name}}
        Comment=Installs Puck and puts it in your Steam library
        Exec=sh -c "mkdir -p ~/.cache; if curl -fsSL --retry 5 {{Root}}/{{Shell}} -o ~/.cache/puck-install.sh; then sh ~/.cache/puck-install.sh --window; else zenity --error --width=420 --title=Puck --text='Puck could not be reached. Check the network and open this file again.'; fi"
        Icon=applications-games
        Terminal=false
        StartupNotify=true
        """;
    private string PageText() => $$"""
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{Name}}</title>
        <style>
            :root { color-scheme: light dark; --paper: light-dark(#e7e4ed, #1b1924); --ink: light-dark(#2b2736, #ebe7f2); --soft: light-dark(#5a5470, #b5aec3); --accent: light-dark(#ad3a53, #f2879a); --on: light-dark(#fdf0f3, #2a0d14); --rule: light-dark(#d0cbdc, #363145); }
            body { background: var(--paper); color: var(--ink); font: 1.1rem/1.5 Georgia, serif; margin: 0 auto; max-width: 34rem; padding: 3rem 1.25rem; }
            h1 { font-size: 2.4rem; margin: 0; }
            a.get { background: var(--accent); border-radius: .5rem; color: var(--on); display: block; font-size: 1.25rem; margin: 1.5rem 0 .5rem; padding: .9rem 1.25rem; text-align: center; text-decoration: none; }
            a.other { color: var(--accent); }
            p, li { color: var(--soft); }
            details { border-top: 1px solid var(--rule); margin-top: 2rem; padding-top: 1rem; }
            code { font-size: .85rem; overflow-wrap: anywhere; }
            body[data-os=linux] .windows, body[data-os=windows] .linux { display: none; }
        </style>
        <body data-os="windows">
        <h1>{{Name}}</h1>
        <p>Version {{Manifest.Version}}{{(IsOfficial ? string.Empty : ". This is not an official release")}}</p>
        <div class="windows">
            <a class="get" href="{{Windows}}" download>Download for Windows</a>
            <p>Open the file. Puck installs and starts.</p>
            <a class="other" href="#linux" data-to="linux">Steam Deck or Linux?</a>
        </div>
        <div class="linux">
            <a class="get" id="desktop" href="{{Desktop}}" download>Download for Steam Deck and Linux</a>
            <p>Open the file. Puck installs, and on SteamOS it is in your Steam library when the window says so.</p>
            <a class="other" href="#windows" data-to="windows">Windows?</a>
        </div>
        <details><summary>For testers and machines without a desktop</summary>
            <p>Linux: <code>{{ShellLine}}</code></p>
            <p>PowerShell: <code>{{PowerShellLine}}</code></p>
            <p>Root key: <code>{{Anchor.Domain}}</code></p>
        </details>
        <script>
            const show = os => document.body.dataset.os = os;
            show(location.hash.slice(1) || (/Linux/.test(navigator.userAgent) ? 'linux' : 'windows'));
            document.querySelectorAll('[data-to]').forEach(link => link.onclick = () => show(link.dataset.to));
            if (/Firefox/.test(navigator.userAgent)) { document.getElementById('desktop').href = '{{DesktopForFirefox}}'; }
        </script>
        </body>
        </html>
        """;
}
