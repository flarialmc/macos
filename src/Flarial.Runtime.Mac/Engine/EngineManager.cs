using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Flarial.Runtime.Linux.Engine;

/// <summary>The Rosetta Wine, Mullion and GDK components from a hash-pinned Blockintosh release.</summary>
sealed class EngineManager : IEngine
{
    const string PinnedRevision = "blockintosh-0.7.0-build84";
    const string ArchiveName = "Blockintosh-0.7.0-build84.zip";
    const string EngineUrl = "https://github.com/multision/blockintosh-releases/releases/download/v0.7.0-beta.84/" + ArchiveName;
    const string EngineSha = "6b9ea801ce62545755820114e6d8298f374bee28f87ce4dcd2d2bb22bac73d75";
    const string BackendDirectory = "Blockintosh.app/Contents/Resources/backend/";
    internal const string WineContents = "runtime/wine/Blockintosh Wine x86_64.app/Contents";
    internal const string RendererDirectory = WineContents + "/lib/dxmt";

    static bool Seeded => new DirectoryInfo(Paths.Engine).LinkTarget is not null;

    public string ProtonDir => Paths.Engine;
    public string Wine => Paths.Wine;
    public string Wineserver => Paths.Wineserver;
    public string UmuRun => "";
    public string Revision => Seeded ? "seeded" : File.Exists(Paths.EngineRev) ? File.ReadAllText(Paths.EngineRev).Trim() : "";

    public bool IsProtonReady => (Seeded || Revision == PinnedRevision) && HasRuntime(Paths.Engine);
    public bool IsUmuReady => true;

    public async Task EnsureProtonAsync(IProgress<double>? progress, CancellationToken ct)
    {
        Paths.Ensure();
        if (IsProtonReady) { progress?.Report(1); return; }
        if (!SystemDependencies.RosettaInstalled) throw new InvalidOperationException("Rosetta 2 is required to run Minecraft. Install it from the setup prompt and try again.");

        var archive = Path.Combine(Paths.Cache, ArchiveName);
        await Download.FileAsync(EngineUrl, archive, EngineSha, (d, t) => progress?.Report(t > 0 ? 0.85 * d / t : 0), ct);
        ct.ThrowIfCancellationRequested();

        var tmp = Path.Combine(Paths.EngineDir, ".extract");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        var extract = Proc.Info("/usr/bin/tar", ["-xf", archive, "-C", tmp, "--strip-components", "4",
            BackendDirectory + "runtime/wine", BackendDirectory + "artifacts/gdk-build",
            BackendDirectory + "artifacts/gdk-runtime", BackendDirectory + "artifacts/winrt-build"]);
        var code = await Proc.RunAsync(extract, Path.Combine(Paths.Logs, "setup.log"), TimeSpan.FromMinutes(20), ct);
        ct.ThrowIfCancellationRequested();
        if (code != 0) throw new IOException($"tar failed ({code}) extracting the engine");
        progress?.Report(0.95);

        if (!HasRuntime(tmp)) throw new InvalidDataException("The engine archive is missing Wine, Mullion or WineGDK.");
        Remove(Paths.Engine);
        Directory.Move(tmp, Paths.Engine);
        File.WriteAllText(Paths.EngineRev, PinnedRevision);
        File.Delete(archive);
        progress?.Report(1);
    }

    internal static bool HasRuntime(string directory) =>
        File.Exists(Path.Combine(directory, WineContents, "bin", "wine")) &&
        File.Exists(Path.Combine(directory, WineContents, "bin", "wineserver")) &&
        File.Exists(Path.Combine(directory, RendererDirectory, "x86_64-windows", "d3d12.dll")) &&
        File.Exists(Path.Combine(directory, RendererDirectory, "x86_64-unix", "winemetal.so")) &&
        File.Exists(Path.Combine(directory, "artifacts", "gdk-build", "xgameruntime.dll")) &&
        File.Exists(Path.Combine(directory, "artifacts", "gdk-runtime", "xgameruntime.dll.threading"));

    public Task EnsureUmuAsync(IProgress<double>? progress, CancellationToken ct)
    {
        progress?.Report(1);
        return Task.CompletedTask;
    }

    static void Remove(string path)
    {
        if (new FileInfo(path).LinkTarget is { }) File.Delete(path);
        else if (Directory.Exists(path)) Directory.Delete(path, true);
    }
}
