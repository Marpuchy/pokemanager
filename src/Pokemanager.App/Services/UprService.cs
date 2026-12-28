using Pokemanager.App.Resources;
using Pokemanager.Model.Data;
using Pokemanager.Model.Mods;
using Pokemanager.Model.Projects;
using Pokemanager.Randomizer;

namespace Pokemanager.App.Services;

/// <summary>The UPR ZX bundled with the app, the system Java and the randomization cache.</summary>
public sealed class UprService
{
    private UprTools? tools;
    private bool searched;
    private UprSettingsDescription? defaultTweaksForRom;

    /// <summary>Mega Stones per romfs stack: reading them opens two archives, and every lookup needs them.</summary>
    private readonly Dictionary<string, int[]> megaStones = new(StringComparer.OrdinalIgnoreCase);

    public UprService()
    {
    }

    /// <summary>A cache of its own and ready-made tools, so a test needs neither the user's cache nor Java.</summary>
    internal UprService(string cacheRoot, UprTools toolsForTest, ModLibrary? modLibrary = null)
    {
        Cache = new RandomizationCache(cacheRoot);
        ModdedRoms = new ModdedRomCache(Path.Combine(cacheRoot, "modded-roms"));
        Mods = modLibrary ?? ModLibrary.Default;
        tools = toolsForTest;
        searched = true;
    }

    public RandomizationCache Cache { get; } = new(RandomizationCache.DefaultRoot);

    /// <summary>Base ROMs with a project's mods packed into them, which is what UPR and the build are handed.</summary>
    public ModdedRomCache ModdedRoms { get; } = new(ModdedRomCache.DefaultRoot);

    /// <summary>The user's own copies of the mod files. Pokemanager ships none of them and hosts none of them.</summary>
    public ModLibrary Mods { get; } = ModLibrary.Default;

    public UprTools? Tools
    {
        get
        {
            if (!searched)
            {
                tools = UprLocator.Find();
                searched = true;
            }
            return tools;
        }
    }

    public string StatusText => Tools is { } t
        ? string.Format(Strings.Upr_Status_Ok, t.JavaMajorVersion)
        : File.Exists(UprLocator.BundledJar)
            ? string.Format(Strings.Upr_Status_NoJava, UprLocator.MinimumJava)
            : string.Format(Strings.Upr_Status_NoJar, UprLocator.BundledJar);

    /// <summary>
    /// The options that are part of the cache key besides the ROM, the preset, the seed and the jar
    /// (<see cref="RandomizationCache.Key"/>). Every path goes through here, so a randomization is looked up under the
    /// key it was written with: reading them from somewhere else left the item options out of the key on the way in,
    /// and the lookup then missed every time the user had turned one on.
    /// </summary>
    public (bool AllItems, IReadOnlyList<int>? GoodItems, IReadOnlyList<int>? Starters, UprRules? Rules) CacheOptions(Project project)
    {
        var r = project.Randomization;
        return (r.AllowAllItems, r.MegaStonesInPool ? MegaStones(project) : null, Starters(project), Rules(project));
    }

    /// <summary>The application's randomizer rules, or null when none is on (then the key is what it always was).</summary>
    public static UprRules? Rules(Project project)
    {
        var r = project.Randomization;
        if (!r.HasRandomizerRules)
            return null;
        var t = project.Tweaks;
        int trainers = (int)Math.Round(t.TrainerLevelPercent);
        int wild = (int)Math.Round(t.WildLevelPercent);
        int statics = (int)Math.Round(t.StaticLevelPercent);
        var l = r.Progression.Valid();
        return new UprRules(r.EvolutionProgression, r.TrainerLegendariesFrom, r.EvolutionLevelCap,
            r.EvolutionProgression || r.TrainerLegendariesFrom > 0 ? trainers : 0, r.EvolutionProgression ? wild : 0, r.EvolutionProgression || r.TrainerLegendariesFrom > 0 ? statics : 0,
            l.FirstUntil, l.FirstPercent, l.DropUntil, l.DropPercent, l.FinalFrom);
    }

    private readonly Dictionary<string, int[]?> starters = new(StringComparer.Ordinal);

    /// <summary>
    /// The starters the randomization is given when the project asks for mega starters (two evolutions and a mega in
    /// the line, <see cref="MegaStarters"/>), drawn from the seed; null otherwise. Chosen before randomizing and handed
    /// to the randomizer, so the randomization itself has them — the editor shows them and the rival carries them —
    /// instead of the build changing the starters afterwards (2026-11-13, user). Read from the project's stack without
    /// the randomization, like <see cref="MegaStones"/>, so both sides of the cache get the same three.
    /// </summary>
    public IReadOnlyList<int>? Starters(Project project)
    {
        if (!project.Tweaks.MegaStarters)
            return null;
        var layers = project.ReadLayers(null, Mods);
        string key = string.Join('|', layers.Roots) + "#" + project.Randomization.Seed;
        if (!starters.TryGetValue(key, out int[]? picked))
        {
            try
            {
                picked = MegaStarters.Pick(GameData.Load(layers, project.Game), project.Randomization.Seed);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
            {
                picked = null;
            }
            starters[key] = picked;
        }
        return picked;
    }

    /// <summary>
    /// The game's Mega Stones, read from the project's own dump and its mods. Not from the editing session: the
    /// session's base is the randomization itself, which is what the key is for, so taking the list from there would
    /// need the key before the key could be built. What is read is the project's read stack without the randomization
    /// — nothing randomizes the mega evolution table and no editable table touches it — so both sides of the cache get
    /// the same list.
    /// </summary>
    public IReadOnlyList<int> MegaStones(Project project)
    {
        // Read through the project's own read stack, so a mod that replaces the mega evolution table is seen. The
        // randomization is deliberately left out of the stack (it is what the key is for, so taking the list from
        // there would need the key before the key could be built), and the key is the whole stack, so two projects
        // with different mods over the same dump do not share an answer.
        var layers = project.ReadLayers(null, Mods);
        string key = string.Join('|', layers.Roots);
        if (!megaStones.TryGetValue(key, out int[]? stones))
            megaStones[key] = stones = GameData.ReadMegaStones(layers, project.Game);
        return stones;
    }

    /// <summary>UPR output already generated for the project, without running anything.</summary>
    public UprResult? TryGetCached(Project project, byte[]? effectivePreset)
    {
        var r = project.Randomization;
        if (!r.IsReady || effectivePreset is null || project.ResolveRomFile() is not { } rom || Tools is not { } t)
            return null;
        return Exact(project, effectivePreset, rom, t) ?? Installed(project, effectivePreset);
    }

    /// <summary>
    /// The randomization to read the game with: the project's own, or else the one the player's ROM was built from,
    /// also while "randomize" is unticked or its options have changed without building (2026-12-27, user: the save's
    /// abilities came out as the plain game's after the box had been unticked, and writing the save would have used
    /// them). Only for reading: what a build packs is decided by <see cref="TryGetCached"/>.
    /// </summary>
    public UprResult? Playing(Project project)
    {
        var r = project.Randomization;
        if (TryGetCached(project, r.Preset) is { } own)
            return own;
        return r.InstalledSeed is { } seed && r.InstalledRandomization is { } key && Cache.TryGetFolder(key, seed) is { } installed
            ? Repaired(project, installed) with { Earlier = false } // nothing to offer: the next build does not reuse it
            : null;
    }

    /// <summary>
    /// The randomization the installed ROM was built from, when the exact key misses: an update of the patched
    /// randomizer changes every key, and until the next build the player's ROM is still that one. Reading the plain
    /// game instead showed the original abilities and teams, and an edit of the save wrote the original ability over the
    /// one the game uses (2026-11-10, user). Only for the seed that is installed.
    /// </summary>
    private UprResult? Installed(Project project, byte[] effectivePreset)
    {
        var r = project.Randomization;
        if (r.InstalledSeed != r.Seed)
            return null;
        UprResult? found;
        if (r.InstalledRandomization is { } key)
            // Recorded by the build: only while nothing that decides the randomization changed since (options, item
            // options, mods), so changing the options still randomizes again.
            found = r.InstalledRandomizationStamp == OptionsStamp(project, effectivePreset) ? Cache.TryGetFolder(key, r.Seed) : null;
        else
            // A ROM built before the folder was recorded: the newest of the same preset and seed.
            found = Cache.FindEarlier(effectivePreset, r.Seed);
        return found is null ? null : Repaired(project, found);
    }

    /// <summary>
    /// What decides a randomization apart from the randomizer itself: the base ROM, the preset, the seed, the item
    /// options and the mods' files. Recorded at build with <see cref="Project"/>'s installed randomization.
    /// </summary>
    public string OptionsStamp(Project project, byte[] effectivePreset)
    {
        var r = project.Randomization;
        var (allItems, goodItems, picked, rules) = CacheOptions(project);
        string rom = project.ResolveRomFile() is { } path && File.Exists(path)
            ? $"{Path.GetFullPath(path).ToUpperInvariant()}|{new FileInfo(path).Length}|{File.GetLastWriteTimeUtc(path).Ticks}"
            : "";
        string mods = "";
        if (!project.Mods.HasNoRomMods)
        {
            try
            {
                mods = string.Join(',', ModdedFiles(project).Files.Select(f => $"{f.TitlePath}:{f.Sha256}"));
            }
            catch (InvalidOperationException ex)
            {
                mods = ex.Message;
            }
        }
        string material = string.Join('|', rom, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(effectivePreset)),
            r.Seed, allItems, string.Join('.', goodItems ?? []), mods);
        if (picked is { Count: > 0 })
            material += "|starters:" + string.Join('.', picked);
        if (rules is not null)
            material += "|" + rules.Key;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(material)))[..24];
    }

    private UprResult? Exact(Project project, byte[] effectivePreset, string rom, UprTools t)
    {
        var r = project.Randomization;
        // A project with mods is randomized over the base ROM with the mods packed in, so that is the ROM the key was
        // made with: looking it up under the plain ROM missed every time, and the editor then showed the game without
        // its randomization.
        if (!project.Mods.HasNoRomMods)
        {
            try
            {
                var (files, _) = ModdedFiles(project);
                if (files.Count > 0)
                {
                    if (ModdedRoms.TryGet(rom, files) is not { } modded)
                        return null;
                    rom = modded;
                }
            }
            catch (InvalidOperationException)
            {
                return null; // a mod that cannot be read cannot have been randomized either
            }
        }
        var (allItems, goodItems, picked, rules) = CacheOptions(project);
        return Cache.TryGet(rom, effectivePreset, r.Seed, t.JarPath, allItems, goodItems, picked, rules) is { } found ? Repaired(project, found) : null;
    }

    /// <summary>
    /// The randomizer's output with the evolutions it dropped put back (<see cref="EvolutionRepair"/>). Done on the
    /// cached files themselves, so the editor and the build read the same thing; a second pass changes nothing, which
    /// is also what repairs a randomization cached before this existed.
    /// </summary>
    private UprResult Repaired(Project project, UprResult result)
    {
        try
        {
            EvolutionRepair.RepairOutput(Path.Combine(result.TitleDirectory, "romfs"), project.ReadLayers(null, Mods), project.Game);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            // The randomization stays as the randomizer left it.
        }
        return result;
    }

    /// <summary>
    /// The project's randomization, from the cache or run now. The counterpart of <see cref="TryGetCached"/>: both
    /// build the key from <see cref="CacheOptions"/>, so what the build stores is what the lookup finds.
    /// </summary>
    public async Task<UprResult> RandomizeAsync(UprTools t, Project project, string romFile, byte[] preset,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var (allItems, goodItems, picked, rules) = CacheOptions(project);
        var result = await Cache.GetOrCreateAsync(new UprRunner(t), t, romFile, preset, project.Randomization.Seed, progress,
            cancellationToken, allItems, goodItems, GameCounts(project), picked, rules);
        return Repaired(project, result);
    }

    /// <summary>
    /// The real number of species, extra forms and moves when a mod gave the game more than it ships with, or null
    /// for a game as it ships (UPR ZX then uses its own numbers, as it always did). Read from the project's stack
    /// without the randomization, which is the data the modded base ROM handed to UPR holds.
    /// </summary>
    public UprGameCounts? GameCounts(Project project)
    {
        if (project.Mods.HasNoRomMods)
            return null;
        var data = GameData.Load(project.ReadLayers(null, Mods), project.Game);
        if (!data.IsExpanded)
            return null;
        // The mod's items go into what the randomizer places by default (2026-11-25, user): the ones its evolutions use, and
        // its Mega Stones when the Mega Stones option is on.
        var evolutionItems = data.Evolutions.SelectMany(e => e.InUse())
            .Where(x => EvolutionSlots.ArgumentOf(x.Evolution.Method) == EvolutionArgument.Item && x.Evolution.Argument > 0 && x.Evolution.Argument < data.Items.Length)
            .Select(x => x.Evolution.Argument).Distinct().Order().ToList();
        return new UprGameCounts(data.LastSpecies, data.Personal.Length - data.SpeciesCount, data.Moves.Length - 1,
            evolutionItems, project.Randomization.MegaStonesInPool ? data.MegaStones.Where(s => s > 0).Distinct().Order().ToList() : null,
            [.. BattleSafety.UnsafeLines(data).Order()]);
    }

    /// <summary>
    /// What the project's mods put into the ROM, and the installations they come from. Shared by the build and the
    /// cache lookup so both name the same modded base.
    /// </summary>
    private (List<ModdedRomFile> Files, List<ModInstallation> Installed) ModdedFiles(Project project)
    {
        var installed = new List<ModInstallation>();
        var files = new List<ModdedRomFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in project.Mods.EnabledRomMods)
        {
            var definition = ModCatalog.Find(id)
                             ?? throw new InvalidOperationException(string.Format(Strings.Mods_UnknownMod, id));
            var installation = Mods.Inspect(definition);
            if (installation.Problem is { } problem)
                throw new InvalidOperationException(problem);
            installed.Add(installation);
            // The library is one for both games, and the other game's executable does not even start (2026-12-25, user:
            // a new Ultra Sun run closed on Play with the library of an earlier Ultra Moon project).
            if (id == ModCatalog.UsumExpansionId
                && installation.Contents.FirstOrDefault(c => c.TitlePath == "code.bin") is { } executable
                && ExpansionFixes.IsOtherGame(executable.LocalPath, Path.Combine(project.ExeFsPath, "code.bin")))
                throw new InvalidOperationException(string.Format(Strings.Mods_OtherGame, definition.Name, Pokemanager.Model.Dump.GameTitleExtensions.DisplayName(project.Game)));
            // Earlier mods in the list win, the same order the read layers use.
            foreach (var original in installation.Contents.Where(c => seen.Add(c.TitlePath)))
            {
                // The Expansion's Battle.cro goes in with the fixes its published file lacks (2026-12-24).
                var content = id == ModCatalog.UsumExpansionId
                    ? ExpansionFixes.ForRom(original, Path.Combine(Path.GetDirectoryName(ModdedRoms.Root)!, "mod-fixes"))
                    : original;
                files.Add(new ModdedRomFile(content.TitlePath, content.LocalPath, content.Sha256));
            }
        }
        return (files, installed);
    }

    /// <summary>
    /// The mods' files too big to be packed into the ROM (the Expansion's 2.27 GB model archive), which the build puts
    /// in the emulator's LayeredFS folder instead. Empty for a project without them, so a build takes them away again.
    /// </summary>
    public IReadOnlyList<ModContent> EmulatorFiles(Project project)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<ModContent>();
        foreach (string id in project.Mods.EnabledRomMods)
        {
            if (ModCatalog.Find(id) is not { } definition)
                continue;
            files.AddRange(Mods.Inspect(definition).EmulatorContents.Where(c => seen.Add(c.TitlePath)));
        }
        return files;
    }

    /// <summary>
    /// The base ROM the rest of the pipeline must work on: the project's own ROM with its mods packed into it, or the
    /// plain ROM when it has none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the stage that runs <b>before</b> the randomization. A mod of this kind replaces whole files, so it
    /// cannot share the tables with UPR: applied afterwards it wipes the randomization, applied to the dump alone it
    /// leaves UPR randomizing the species the game shipped with. Packing a base ROM that already has the mod and
    /// handing UPR that one is what makes the randomization cover the species the mod added.
    /// </para>
    /// <para>
    /// <b>A project with no mods gets its own ROM back, untouched</b>, so nothing of the build changes for it — and
    /// so does a project whose only mods are 3GX plugins, which are loaded by the emulator and put nothing in the ROM
    /// (<see cref="ModSettings.EnabledRomMods"/>).
    /// </para>
    /// </remarks>
    /// <returns>The ROM to randomize and to pack from, and the installations it was made of (empty without mods).</returns>
    /// <exception cref="InvalidOperationException">
    /// A mod the project names is unknown to this version, or its files are missing or are not the files they claim to
    /// be. The message says which, and the build stops instead of quietly producing a ROM without the mod.
    /// </exception>
    public async Task<(string Rom, IReadOnlyList<ModInstallation> Installed)> BaseRomAsync(
        Project project, string baseRom, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (project.Mods.HasNoRomMods)
            return (baseRom, []);

        var (files, installed) = ModdedFiles(project);
        if (files.Count == 0)
            return (baseRom, installed);
        if (Tools is not { } t)
            throw new InvalidOperationException(StatusText);
        string rom = await ModdedRoms.GetOrCreateAsync(new UprRunner(t), baseRom, files, progress, cancellationToken);
        return (rom, installed);
    }

    /// <summary>Which misc tweaks the ROM supports. Computed once per session (UPR has to load the ROM).</summary>
    public async Task<IReadOnlySet<string>> AvailableTweaksAsync(string romFile)
    {
        if (Tools is not { } t)
            return new HashSet<string>();
        defaultTweaksForRom ??= await new UprRunner(t).DescribeSettingsAsync(null, romFile);
        return defaultTweaksForRom.Tweaks.Where(x => x.Available).Select(x => x.Name).ToHashSet();
    }
}
