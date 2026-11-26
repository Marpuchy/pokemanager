using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Pokemanager.Randomizer.Resources;

namespace Pokemanager.Randomizer;

/// <summary>Result of a randomization: the game's LayeredFS folder and the UPR log.</summary>
/// <param name="TitleDirectory">Folder <c>&lt;output&gt;/&lt;TitleID&gt;</c> with <c>romfs/</c> and <c>code.bin</c>.</param>
/// <param name="Warnings">Localized warnings reported by UPR.</param>
public sealed record UprResult(long Seed, string TitleDirectory, string LogPath, IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// Made by an earlier version of the randomizer (the patched classes changed since, so its key is another) and found
    /// because it is the one the installed ROM was built from. A build reuses it while the seed and options are the same.
    /// </summary>
    public bool Earlier { get; init; }

    /// <summary>The cache folder (the key) this output lives in.</summary>
    public string CacheKey => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(TitleDirectory))) ?? "";
}

public sealed class UprException(string message, string output) : Exception(message)
{
    public string Output { get; } = output;
}

/// <summary>
/// How many species, extra forms and moves a ROM really has, for a ROM a mod expanded beyond what UPR ZX knows of the
/// game (it has the counts as constants). Passed to the patched classes in <c>tools/upr/patch</c>.
/// </summary>
/// <param name="EvolutionItems">The items the game's evolutions use, so the mod's own (Peat Block…) can be placed too.</param>
/// <param name="MegaStones">The game's Mega Stones, the mod's included.</param>
/// <param name="UnsafeStarters">Species that may not be a starter (the lines the mod hangs on as an opponent's).</param>
public sealed record UprGameCounts(int Species, int Forms, int Moves, IReadOnlyList<int>? EvolutionItems = null, IReadOnlyList<int>? MegaStones = null,
    IReadOnlyList<int>? UnsafeStarters = null)
{
    internal IEnumerable<string> JavaProperties =>
    [
        $"-Dpokemanager.pokemonCount={Species}",
        $"-Dpokemanager.formeCount={Forms}",
        $"-Dpokemanager.moveCount={Moves}",
        $"-Dpokemanager.evolutionItems={string.Join(',', EvolutionItems ?? [])}",
        $"-Dpokemanager.megaStones={string.Join(',', MegaStones ?? [])}",
        $"-Dpokemanager.unsafeStarters={string.Join(',', UnsafeStarters ?? [])}",
    ];
}

/// <summary>
/// The application's own randomizer rules (2026-11-24, user), applied by the patched <c>Gen7RomHandler</c> while it writes
/// the randomization: evolution stage by level, trainer legendaries from a level, evolution levels up to a cap. The
/// level percentages are the application's build-time ones, so the rule sees the level the built ROM will have.
/// </summary>
public sealed record UprRules(bool Progression, int LegendariesFrom, int EvolutionCap, int TrainerPercent, int WildPercent, int StaticPercent,
    int FirstUntil = 19, int FirstPercent = 90, int DropUntil = 34, int DropPercent = 50, int FinalFrom = 55)
{
    private bool DefaultLevels => (FirstUntil, FirstPercent, DropUntil, DropPercent, FinalFrom) == (19, 90, 34, 50, 55);

    internal IEnumerable<string> JavaProperties(long seed) =>
    [
        $"-Dpokemanager.seed={seed}",
        $"-Dpokemanager.progression={(Progression ? "true" : "false")}",
        $"-Dpokemanager.trainerLegendariesFrom={LegendariesFrom}",
        $"-Dpokemanager.evolutionCap={EvolutionCap}",
        $"-Dpokemanager.trainerLevelPercent={TrainerPercent}",
        $"-Dpokemanager.wildLevelPercent={WildPercent}",
        $"-Dpokemanager.staticLevelPercent={StaticPercent}",
        $"-Dpokemanager.firstUntil={FirstUntil}",
        $"-Dpokemanager.firstPercent={FirstPercent}",
        $"-Dpokemanager.dropUntil={DropUntil}",
        $"-Dpokemanager.dropPercent={DropPercent}",
        $"-Dpokemanager.finalFrom={FinalFrom}",
    ];

    /// <summary>
    /// For the cache key: the same seed with other rules is another randomization. The progression's levels only count
    /// when they are not the defaults, so the key of a randomization made before they could be edited stays the same.
    /// </summary>
    public string Key => $"rules:{(Progression ? 1 : 0)}.{LegendariesFrom}.{EvolutionCap}.{TrainerPercent}.{WildPercent}.{StaticPercent}"
        + (Progression && !DefaultLevels ? $".p{FirstUntil}-{FirstPercent}-{DropUntil}-{DropPercent}-{FinalFrom}" : "");
}

/// <summary>Runs the commands of <c>upr/PokemanagerUpr.java</c> on UPR ZX.</summary>
public sealed class UprRunner(UprTools tools)
{
    /// <summary>
    /// The real counts of a ROM a mod expanded, for every command that loads it (randomizing and packing: both open
    /// the ROM through UPR ZX's handler, which fails on species past its own count). Null for a game as it ships.
    /// </summary>
    public UprGameCounts? Counts { get; init; }

    /// <summary>Path of the Java launcher copied next to the binaries.</summary>
    public static string LauncherPath => Path.Combine(AppContext.BaseDirectory, "upr", "PokemanagerUpr.java");

    /// <summary>A new seed, of the same order of magnitude as the ones UPR ZX generates.</summary>
    public static long NewSeed() => Random.Shared.NextInt64(1, 1L << 47);

    /// <summary>Warning codes printed by the launcher (<c>WARNING:CODE</c>) → resource keys.</summary>
    private static readonly Dictionary<string, string> WarningKeys = new()
    {
        ["CUSTOM_STARTERS_CHANGED"] = nameof(Strings.Upr_Warning_CustomStartersChanged),
        ["OLD_PRESET"] = nameof(Strings.Upr_Warning_OldPreset),
    };

    /// <summary>Randomizes and leaves the LayeredFS output in <paramref name="outputDirectory"/> (empty or missing).</summary>
    /// <param name="allItems">Let the item randomization use every item of the game (see the launcher's unlockItems).</param>
    /// <param name="goodItems">Item ids that stop counting as bad ones, so a preset that bans those can still place them.</param>
    /// <param name="starters">Three species the randomization takes as its starters (custom starters, the rival carrying them).</param>
    public async Task<UprResult> RandomizeAsync(
        string presetFile, string romFile, long seed, string outputDirectory,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default, bool allItems = false,
        IReadOnlyList<int>? goodItems = null, UprGameCounts? counts = null, IReadOnlyList<int>? starters = null, UprRules? rules = null)
    {
        if (Directory.Exists(outputDirectory) && Directory.EnumerateFileSystemEntries(outputDirectory).Any())
            throw new IOException(string.Format(Strings.Upr_OutputNotEmpty, outputDirectory));
        Directory.CreateDirectory(outputDirectory);
        string logPath = Path.Combine(outputDirectory, "upr.log");

        progress?.Report(string.Format(Strings.Upr_Randomizing, seed));
        string output = await RunAsync(
            [
                "randomize", presetFile, romFile, outputDirectory, seed.ToString(), logPath, allItems ? "1" : "0",
                string.Join(',', goodItems ?? []), string.Join(',', starters ?? []),
            ],
            progress, cancellationToken, [.. counts?.JavaProperties ?? Counts?.JavaProperties ?? [], .. rules?.JavaProperties(seed) ?? []]);

        string? titleDir = Directory.GetDirectories(outputDirectory).FirstOrDefault(d => Path.GetFileName(d).Length == 16);
        if (titleDir is null || !File.Exists(logPath))
            throw new UprException(Strings.Upr_NoLayeredFs, output);

        var warnings = output.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal))
            .Select(l => l["WARNING:".Length..].Trim())
            .Select(code => WarningKeys.TryGetValue(code, out var key) ? Strings.ResourceManager.GetString(key, Strings.Culture) ?? code : code)
            .ToList();
        return new UprResult(seed, titleDir, logPath, warnings);
    }

    /// <summary>Base ROM + the files in <paramref name="titleDirectory"/> (romfs/ and code.bin) → .cxi.</summary>
    public async Task PackAsync(string romFile, string titleDirectory, string outputCxi, long seed,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(Strings.Upr_Packing);
        await RunAsync(["pack", romFile, titleDirectory, outputCxi, seed.ToString()], progress, cancellationToken);
        if (!File.Exists(outputCxi))
            throw new UprException(Strings.Upr_NoCxi, "");
    }

    /// <summary>Options of a preset (null: UPR ZX defaults).</summary>
    /// <param name="romFile">When given, marks which misc tweaks the game supports (takes a few seconds more).</param>
    public async Task<UprSettingsDescription> DescribeSettingsAsync(byte[]? preset, string? romFile = null, CancellationToken cancellationToken = default)
    {
        using var temp = new TempFile(preset);
        var args = new List<string> { "describe-settings", preset is null ? "-" : temp.Path };
        if (romFile is not null)
            args.Add(romFile);

        string output = await RunAsync(args, null, cancellationToken);
        // UPR prints traces while loading the ROM: the JSON is the last line starting with '{'.
        string json = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'))
                      ?? throw new UprException(Strings.Upr_NoDescription, output);
        return JsonSerializer.Deserialize<UprSettingsDescription>(json, JsonOptions)
               ?? throw new UprException(Strings.Upr_EmptyDescription, output);
    }

    /// <summary>Applies <paramref name="assignments"/> on top of <paramref name="basePreset"/> and returns the resulting .rnqs.</summary>
    public async Task<byte[]> WriteSettingsAsync(byte[]? basePreset, IEnumerable<KeyValuePair<string, string>> assignments,
        CancellationToken cancellationToken = default)
    {
        using var baseFile = new TempFile(basePreset);
        using var lines = new TempFile(Encoding.UTF8.GetBytes(string.Join('\n', assignments.Select(a => $"{a.Key}={a.Value}"))));
        using var output = new TempFile(null);

        await RunAsync(["write-settings", basePreset is null ? "-" : baseFile.Path, lines.Path, output.Path], null, cancellationToken);
        return await File.ReadAllBytesAsync(output.Path, cancellationToken);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Classes of UPR ZX changed for species-expansion mods (<c>tools/upr/patch</c>, sources in <c>upr/patch</c>): put
    /// before the jar on the class path so they replace its own. A ROM without a mod runs exactly as with the jar.
    /// </summary>
    private string ClassPath(params string[] more) =>
        string.Join(Path.PathSeparator,
            new[] { Path.Combine(Path.GetDirectoryName(tools.JarPath)!, "patch") }.Where(Directory.Exists)
                .Append(tools.JarPath).Concat(more));

    private async Task<string> RunAsync(IReadOnlyList<string> arguments, IProgress<string>? progress, CancellationToken cancellationToken,
        IEnumerable<string>? javaProperties = null)
    {
        if (!File.Exists(LauncherPath))
            throw new FileNotFoundException(Strings.Upr_LauncherMissing, LauncherPath);

        var psi = new ProcessStartInfo(tools.JavaPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // UPR looks for auxiliary files (custom names) relative to the working directory.
            WorkingDirectory = Path.GetDirectoryName(tools.JarPath)!,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // The installer compiles the launcher (PokemanagerUpr.class next to the .java), so the bundled runtime needs no
        // compiler; a development build runs the source file with Java's source launcher.
        string launcherDir = Path.GetDirectoryName(LauncherPath)!;
        string[] launcher = File.Exists(Path.Combine(launcherDir, "PokemanagerUpr.class"))
            ? ["-cp", ClassPath(launcherDir), "PokemanagerUpr"]
            : ["-cp", ClassPath(), LauncherPath];
        foreach (string arg in new[] { "-Xmx4096M", "-Dfile.encoding=UTF-8", "-Dstdout.encoding=UTF-8" }
                     .Concat(javaProperties ?? Counts?.JavaProperties ?? []).Concat(launcher))
            psi.ArgumentList.Add(arg);
        foreach (string arg in arguments)
            psi.ArgumentList.Add(arg);

        var output = new StringBuilder();
        using var process = new Process { StartInfo = psi };

        void OnLine(string? line)
        {
            if (line is null)
                return;
            lock (output)
                output.AppendLine(line);
            // UPR prints one line per romfs file: report progress without flooding the UI.
            if (!line.StartsWith("NCCH:", StringComparison.Ordinal) && !line.StartsWith('{') && !line.StartsWith("WARNING:", StringComparison.Ordinal))
                progress?.Report(line);
        }

        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        string text;
        lock (output)
            text = output.ToString();
        if (process.ExitCode != 0)
            throw new UprException(string.Format(Strings.Upr_ExitCode, process.ExitCode, arguments[0]), text);
        return text;
    }

    private sealed class TempFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.GetTempFileName();

        public TempFile(byte[]? content)
        {
            if (content is not null)
                File.WriteAllBytes(Path, content);
        }

        public void Dispose()
        {
            try { File.Delete(Path); } catch (IOException) { }
        }
    }
}
