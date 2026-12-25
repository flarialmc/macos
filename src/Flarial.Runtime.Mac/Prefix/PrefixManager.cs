using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Flarial.Runtime.Linux.Engine;

namespace Flarial.Runtime.Linux.Prefix;

/// <summary>Sets up the macOS Wine prefix with WineGDK, WinRT providers and the Flarial PasswordVault.</summary>
internal sealed class PrefixManager(IEngine engine) : IPrefix
{
    const int SetupVersion = 4;
    const string PickerShim = "mcwinrt.dll";
    static readonly (string Dll, string[] Classes)[] WinRtProviders =
    [
        ("twinapi.appcore.dll",
        [
            "Windows.Security.ExchangeActiveSyncProvisioning.EasClientDeviceInformation",
            "Windows.System.Profile.AnalyticsInfo",
            "Windows.System.UserProfile.AdvertisingManager",
            "Windows.UI.ViewManagement.ApplicationView",
            "Windows.ApplicationModel.DataTransfer.DataTransferManager",
            "Windows.ApplicationModel.Core.CoreApplication",
        ]),
        ("wintypes.dll", ["Windows.Foundation.Metadata.ApiInformation"]),
        ("windows.ui.core.textinput.dll", ["Windows.UI.ViewManagement.Core.CoreInputView"]),
        ("windows.web.dll", ["Windows.Data.Json.JsonValue", "Windows.Data.Json.JsonObject", "Windows.Data.Json.JsonArray"]),
        // Our shim opens Wine's own dialog. Blockintosh's FileOpenPicker needs its launcher's helper process and fails without it.
        (PickerShim, ["Microsoft.Windows.Storage.Pickers.FileOpenPicker"]),
        ("blockintosh.pickers.dll",
        [
            "Windows.Storage.Pickers.FileSavePicker",
            "Windows.Storage.StorageFile",
        ]),
    ];

    internal static readonly string GdkDllOverrides =
        "xgameruntime=n,b;" + string.Join(',', Array.ConvertAll(WinRtProviders, static provider => provider.Dll[..^4])) + "=n,b";

    static string Tweaks()
    {
        var b = new StringBuilder("""
            Windows Registry Editor Version 5.00

            [HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\OEM]
            "ConsoleMode"=dword:00000008

            [HKEY_LOCAL_MACHINE\Software\Microsoft\WindowsRuntime\ActivatableClassId\Windows.Security.Credentials.PasswordVault]
            "DllPath"="C:\\windows\\system32\\flarial_vault.dll"
            "ActivationType"=dword:00000000
            "Threading"=dword:00000000
            "TrustLevel"=dword:00000000

            [HKEY_LOCAL_MACHINE\Software\Microsoft\WindowsRuntime\ActivatableClassId\Windows.Security.Credentials.PasswordCredential]
            "DllPath"="C:\\windows\\system32\\flarial_vault.dll"
            "ActivationType"=dword:00000000
            "Threading"=dword:00000000
            "TrustLevel"=dword:00000000

            [HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Internet Settings\WinHttp]
            "DefaultSecureProtocols"=dword:00000a00

            [HKEY_LOCAL_MACHINE\Software\Microsoft\SchannelTLS\Protocols\TLS 1.3\Client]
            "DisabledByDefault"=dword:00000001

            [HKEY_CURRENT_USER\Environment]
            "MICROSOFT_WINDOWSAPPRUNTIME_BOOTSTRAP_INITIALIZE_SHOWUI"="0"
            "MICROSOFT_WINDOWSAPPRUNTIME_BOOTSTRAP_INITIALIZE_FAILFAST"="0"
            "MICROSOFT_WINDOWSAPPRUNTIME_DEPLOYMENT_INITIALIZE_ONERRORSHOWUI"="0"

            ; No crash debugger: GameInputRedistService.exe always crashes under Wine (NtQueryWnfStateData), and the winedbg it spawned
            ; read as a game crash to the launcher (inject wait, startup retries). A crashing process now just exits.
            [HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\AeDebug]
            "Debugger"=""
            "Auto"="1"

            [HKEY_CURRENT_USER\Software\Wine\Mac Driver]
            "RetinaMode"="y"

            ; Retina mode renders at native pixels, so Wine's own dialogs (the in-game Xbox sign-in prompt, message boxes) need 2x DPI
            ; or they come out half size. The game itself is DPI aware.
            [HKEY_CURRENT_USER\Control Panel\Desktop]
            "LogPixels"=dword:000000c0

            [HKEY_LOCAL_MACHINE\System\CurrentControlSet\Hardware Profiles\Current\Software\Fonts]
            "LogPixels"=dword:000000c0

            """);
        foreach (var (dll, classes) in WinRtProviders)
            foreach (var c in classes)
                b.Append($"\n[HKEY_LOCAL_MACHINE\\Software\\Microsoft\\WindowsRuntime\\ActivatableClassId\\{c}]\n\"DllPath\"=\"C:\\\\windows\\\\system32\\\\{dll}\"\n\"ActivationType\"=dword:00000000\n\"Threading\"=dword:00000000\n\"ThreadingModel\"=\"Both\"\n");

        // Reset the old shim's registration so Wine can handle this class after an upgrade.
        b.Append("\n[-HKEY_LOCAL_MACHINE\\Software\\Microsoft\\WindowsRuntime\\ActivatableClassId\\Windows.UI.Text.Core.CoreTextServicesManager]\n");
        return b.ToString();
    }

    static string Pfx => Paths.Prefix;
    static string Log => Path.Combine(Paths.Logs, "prefix.log");
    static string Marker => Path.Combine(Pfx, ".flarial-prefix");
    static string Sys32 => Path.Combine(Pfx, "drive_c", "windows", "system32");
    string Want => $"{SetupVersion}|{engine.Revision}|{ShimStamp()}";

    static bool Valid =>
        Directory.Exists(Sys32) && StartsWithReg("system.reg") && StartsWithReg("user.reg");

    static bool StartsWithReg(string f)
    {
        try
        {
            using var s = File.OpenRead(Path.Combine(Pfx, f));
            var b = new byte[22]; var n = s.Read(b);
            return Encoding.ASCII.GetString(b, 0, n) == "WINE REGISTRY Version ";
        }
        catch { return false; }
    }

    public bool IsReady => engine.IsProtonReady && Valid && File.Exists(Marker) && File.ReadAllText(Marker).Trim() == Want;

    static byte[] Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var m = new MemoryStream(); s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>Set the prefix up again if an embedded DLL changes.</summary>
    static string ShimStamp() =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([.. Resource("flarial_vault.dll"), .. Resource(PickerShim)]))[..12];

    // ---- process helpers -------------------------------------------------------------------------------------------

    /// <summary>Headless env for wine run directly against the prefix (no menu entries, no Mono/Gecko prompts).</summary>
    static Dictionary<string, string?> WineEnv() => new()
    {
        ["WINEPREFIX"] = Pfx, ["WINEDEBUG"] = "-all", ["WINEDLLOVERRIDES"] = "winemenubuilder.exe=d;mscoree=d;mshtml=d",
        ["WINEARCH"] = "win64", ["WINEMSYNC"] = "0", ["ROSETTA_ADVERTISE_AVX"] = "1",
    };

    static Task<int> Run(System.Diagnostics.ProcessStartInfo i, TimeSpan timeout, CancellationToken ct) => Proc.RunAsync(i, Log, timeout, ct);

    async Task Wine(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var code = await Run(Proc.Info(engine.Wine, args, WineEnv()), timeout, ct);
        await Run(Proc.Info(engine.Wineserver, ["-w"], WineEnv()), TimeSpan.FromSeconds(60), ct); // registry hits disk
        if (code != 0) throw new IOException($"wine {string.Join(' ', args)} failed ({code}); see {Log}");
    }

    // ---- IPrefix ---------------------------------------------------------------------------------------------------

    public async Task EnsureSetupAsync(IProgress<double>? progress, CancellationToken ct)
    {
        Paths.Ensure();
        if (IsReady) { progress?.Report(1); return; }
        if (!engine.IsProtonReady) await engine.EnsureProtonAsync(null, ct);
        Directory.CreateDirectory(Pfx);

        await Wine(["wineboot", "-u"], TimeSpan.FromMinutes(10), ct);
        if (!Valid) throw new IOException($"wineboot did not initialize the prefix; see {Log}");
        progress?.Report(0.5);
        await Wine(["winecfg", "-v", "win10"], TimeSpan.FromMinutes(2), ct);

        Directory.CreateDirectory(Sys32);
        File.WriteAllBytes(Path.Combine(Sys32, "flarial_vault.dll"), Resource("flarial_vault.dll"));
        InstallRuntimeDll("gdk-build", "xgameruntime.dll");
        InstallRuntimeDll("gdk-runtime", "xgameruntime.dll.threading");
        foreach (var (dll, _) in WinRtProviders)
            if (dll == PickerShim) File.WriteAllBytes(Path.Combine(Sys32, dll), Resource(dll));
            else InstallRuntimeDll("winrt-build", dll);
        await ImportRegAsync(Tweaks(), ct);
        File.WriteAllText(Marker, Want);
        progress?.Report(1);
    }

    void InstallRuntimeDll(string directory, string name) =>
        File.Copy(Path.Combine(engine.ProtonDir, "artifacts", directory, name), Path.Combine(Sys32, name), true);

    async Task ImportRegAsync(string reg, CancellationToken ct)
    {
        var file = Path.Combine(Paths.Run, "prefix-" + Guid.NewGuid().ToString("N") + ".reg");
        Directory.CreateDirectory(Paths.Run);
        await using (var fs = new FileStream(file, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            await fs.WriteAsync(new UTF8Encoding(false).GetBytes(reg.Replace("\r", "").Replace("\n", "\r\n")), ct);
        try { await Wine(["regedit", "/S", WinPath(file)], TimeSpan.FromMinutes(3), ct); }
        finally { File.Delete(file); }
    }

    static string WinPath(string unix) => "Z:" + unix.Replace('/', '\\');

    public async Task SetRefreshTokenAsync(string? token, CancellationToken ct)
    {
        if (HiveEdit.SetString(Path.Combine(Pfx, "system.reg"), @"Software\\Wine\\WineGDK", "RefreshToken", token)) return;
        var value = token is null ? "-" : "\"" + token.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        await ImportRegAsync($"Windows Registry Editor Version 5.00\n\n[HKEY_LOCAL_MACHINE\\Software\\Wine\\WineGDK]\n\"RefreshToken\"={value}\n", ct);
    }

    public async Task PrepareGameAsync(string gameDir, IProgress<double>? progress, CancellationToken ct)
    {
        await InstallGameInputAsync(Path.Combine(gameDir, "Installers", "GameInputRedist.msi"), ct);
        progress?.Report(1);
    }

    /// <summary>
    /// The game loads system32\GameInputRedist.dll when its version is at least that of system32\GameInput.dll (Wine's builtin has none),
    /// so the redist from the game's own Installers folder is installed and its client DLL copied there. Keyboard and mouse work with it;
    /// its service crashes under Wine (NtQueryWnfStateData), so controllers do not yet.
    /// </summary>
    async Task InstallGameInputAsync(string msi, CancellationToken ct)
    {
        if (!File.Exists(msi) || !Valid) return;
        var sha = await HashCache.Sha256Async(msi);
        var done = Path.Combine(Pfx, ".flarial-gameinput");
        var dst = Path.Combine(Sys32, "GameInputRedist.dll");
        if (File.Exists(done) && File.ReadAllText(done).Trim() == sha && File.Exists(dst)) return;
        await Wine(["msiexec", "/i", WinPath(msi), "/qn"], TimeSpan.FromMinutes(3), ct);
        var dll = Path.Combine(Pfx, "drive_c", "Program Files", "Microsoft GameInput", "x64", "GameInputRedist.dll");
        if (!File.Exists(dll)) throw new IOException($"GameInput redist install produced no GameInputRedist.dll; see {Log}");
        File.Copy(dll, dst, true);
        await ImportRegAsync("""
            Windows Registry Editor Version 5.00

            [HKEY_LOCAL_MACHINE\Software\Microsoft\GameInput]
            "RedistDir"="C:\\Program Files\\Microsoft GameInput\\x64"
            """, ct);
        File.WriteAllText(done, sha);
    }
}
