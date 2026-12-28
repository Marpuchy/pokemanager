using Pokemanager.App.Services;
using Pokemanager.Model.Projects;

namespace Pokemanager.Tests.App;

/// <summary>What the editor reads the game with, against what a build packs (2026-12-27).</summary>
public sealed class PlayingRandomizationTests
{
    [Fact]
    public void UntickingRandomize_StillReadsTheInstalledRom_ButABuildDoesNotUseIt()
    {
        var upr = new UprService();
        const long seed = 4242;
        string key = "TEST" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant();
        string folder = Path.Combine(upr.Cache.Root, key);
        string title = Path.Combine(folder, "output", "00040000001B5000");
        try
        {
            Directory.CreateDirectory(Path.Combine(title, "romfs"));
            File.WriteAllText(Path.Combine(folder, "output", "upr.log"), $"Randomizer Version: 4.6.1\nRandom Seed: {seed}\n");
            File.WriteAllText(Path.Combine(folder, ".complete"), "");
            var project = new Project { DumpDirectory = folder };
            var r = project.Randomization;
            (r.Enabled, r.Seed, r.Preset, r.InstalledSeed, r.InstalledRandomization) = (false, seed, [1, 2, 3], seed, key);

            Assert.Null(upr.TryGetCached(project, r.Preset));
            Assert.Equal(key, upr.Playing(project)?.CacheKey);
            Assert.False(upr.Playing(project)!.Earlier);

            // A build without randomizing forgets the installed one: then the plain game is the one being played.
            (r.InstalledSeed, r.InstalledRandomization) = (null, null);
            Assert.Null(upr.Playing(project));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
