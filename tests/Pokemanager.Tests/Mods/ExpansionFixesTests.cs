using System.Security.Cryptography;
using Pokemanager.Model.Mods;

namespace Pokemanager.Tests.Mods;

/// <summary>The fixes of the Expansion's official source put into the Battle.cro it publishes (2026-12-24).</summary>
public sealed class ExpansionFixesTests
{
    /// <summary>The published file of commit 5c568e9, from the library the real tests use.</summary>
    private static string? Published()
    {
        if (Environment.GetEnvironmentVariable("POKEMANAGER_MOD_LIBRARY") is not { Length: > 0 } library)
            return null;
        string path = Path.Combine(library, ModCatalog.UsumExpansionId, "romfs", "Battle.cro");
        return File.Exists(path) ? path : null;
    }

    [Fact]
    public void ThePublishedFile_GetsTheModelMemoryAndTheAbilityGuess()
    {
        Assert.SkipWhen(Published() is null, "POKEMANAGER_MOD_LIBRARY is not set.");
        byte[] file = File.ReadAllBytes(Published()!);
        byte[] copy = [.. file];
        byte[]? result = ExpansionFixes.Apply(file);

        Assert.NotNull(result);
        Assert.Equal(copy, file); // the original is not touched
        Assert.Equal(file.Length, result.Length);
        // Computed apart, from the build of the official source: its bytes in the five places over the published file.
        Assert.Equal("C4676879D64850349B66F453B926661810D6DEA08752FAC5D22E32E3AA4E1C3E", Convert.ToHexString(SHA256.HashData(result)));
        Assert.Null(ExpansionFixes.Apply(result)); // nothing left to do
    }

    [Fact]
    public void AnotherVersionOfTheFile_GoesInUntouched()
    {
        Assert.Null(ExpansionFixes.Apply(new byte[1_425_408]));
        Assert.Null(ExpansionFixes.Apply(new byte[16]));
        string directory = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(directory, "Battle.cro");
        File.WriteAllBytes(path, new byte[1_425_408]);
        var content = new ModContent(ExpansionFixes.TitlePath, path, "AA");
        Assert.Same(content, ExpansionFixes.ForRom(content, Path.Combine(directory, "fixes")));
        Assert.False(Directory.Exists(Path.Combine(directory, "fixes")));
        var other = new ModContent("romfs/Bag.cro", path, "BB");
        Assert.Same(other, ExpansionFixes.ForRom(other, directory));
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void ForRom_PacksTheFixedCopyAndLeavesTheLibrary()
    {
        Assert.SkipWhen(Published() is null, "POKEMANAGER_MOD_LIBRARY is not set.");
        string directory = Directory.CreateTempSubdirectory().FullName;
        var content = new ModContent(ExpansionFixes.TitlePath, Published()!, "AA");
        var packed = ExpansionFixes.ForRom(content, directory);
        Assert.NotEqual(content.LocalPath, packed.LocalPath);
        Assert.Equal(packed.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(packed.LocalPath))));
        Assert.Equal(packed, ExpansionFixes.ForRom(content, directory)); // the same copy again
        Directory.Delete(directory, recursive: true);
    }
}
