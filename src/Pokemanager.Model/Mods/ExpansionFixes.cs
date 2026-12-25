namespace Pokemanager.Model.Mods;

/// <summary>
/// Fixes of the USUM Expansion's own official source that the <c>Battle.cro</c> it publishes does not carry (2026-12-24,
/// user: "check the mod's bugs, update it, say what can make it crash and see whether we can avoid it").
/// </summary>
/// <remarks>
/// <para>
/// <b>Measured.</b> The author's source (<c>Aqua-0/Gen-Vii-Expansion-Source</c>, 2026-12-22) was built from a clean Ultra
/// Moon and gave exactly the hash it declares; compared with the published file (commit 5c568e9), two of the things only
/// the source has are taken here, byte for byte:
/// </para>
/// <para>
/// <b>The memory of a Pokémon in battle</b> (<c>battle/presentation/model_heap.S</c>). The game gives each battle slot
/// 0x330000 bytes (3264 KiB). None of the game's own models weighs more than 3178 KiB unpacked; 187 of the mod's weigh
/// more, up to 8426, Galarian Weezing among them, which players report to freeze the game as it comes out. The source
/// raises the slot to 3584 or 4096 KiB when the battle has the memory to spare, and leaves it as it was when not.
/// </para>
/// <para>
/// <b>The opponent's guess of your ability</b> (<c>battle/abilities/wide_ids.S</c>). The published file cuts the ability
/// to one byte there, so the opponent plays against another ability when yours is one of the mod's (256 and up).
/// </para>
/// <para>
/// Applied to a copy as the ROM is packed: the library keeps the mod's file as its author published it, and its hash
/// still says so. Each place is changed only if all of them hold the bytes the published file has, so another version of
/// the file goes in untouched.
/// </para>
/// </remarks>
public static class ExpansionFixes
{
    /// <summary>The file they apply to, as the ROM packer names it.</summary>
    public const string TitlePath = "romfs/Battle.cro";

    private static readonly (int Offset, string Before, string After)[] Patches =
    [
        // Battle model memory: the detour, the two instructions that would undo the size, and the routine.
        (0x33288, "00005AE3", "5C9F03EA"),
        (0x33988, "58708DE5", "00F020E3"),
        (0x339A0, "010840E2", "00F020E3"),
        (0x11B000, new string('0', 80), "3308A0E315085AE305A74AA20E07A0A321085AE302A64AA20105A0A358008DE500005AE39860FCEA"),
        // The opponent's guess among the three abilities of the species, as halfwords.
        (0x4BD94,
            "0540A0E10DB0A0E104A08DE20420DBE70710A0E10900A0E15DC800EB7000FFE60500CAE701508512014084E2030054E3F5FFFF3A000055E30300000AE80098E50510A0E1F8D0FEEB0060DAE7",
            "0DB0A0E104A08DE203408DE20120DBE40710A0E10900A0E15DC800EB000050E3B200CA100150851204005BE1F6FFFF3A000055E30400000AE80098E50510A0E1F9D0FEEB80008DE0B460D0E1"),
    ];

    /// <summary>The file with the fixes, or null when it is not a version they are written for (or already has them).</summary>
    public static byte[]? Apply(byte[] battle)
    {
        foreach (var (offset, before, _) in Patches)
        {
            byte[] expected = Convert.FromHexString(before);
            if (offset + expected.Length > battle.Length || !battle.AsSpan(offset, expected.Length).SequenceEqual(expected))
                return null;
        }
        byte[] result = [.. battle];
        foreach (var (offset, _, after) in Patches)
            Convert.FromHexString(after).CopyTo(result, offset);
        return result;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, long, DateTime, string), bool> OtherGames = new();

    /// <summary>
    /// Whether the mod's executable was made for the other game (Ultra Moon's in an Ultra Sun project, or the reverse).
    /// Measured: the mod's is 99.97 % the bytes of its own game's and 68 % of the other's. An executable of another
    /// size, or one that cannot be read, says nothing.
    /// </summary>
    public static bool IsOtherGame(string modExecutable, string gameExecutable)
    {
        var mod = new FileInfo(modExecutable);
        var game = new FileInfo(gameExecutable);
        if (!mod.Exists || !game.Exists || mod.Length != game.Length || mod.Length < 0x100000)
            return false;
        return OtherGames.GetOrAdd((mod.FullName, mod.Length, mod.LastWriteTimeUtc, game.FullName), _ =>
        {
            byte[] a = File.ReadAllBytes(mod.FullName), b = File.ReadAllBytes(game.FullName);
            int same = 0;
            for (int i = 0; i < a.Length; i++)
                if (a[i] == b[i])
                    same++;
            return same < a.Length * 0.9;
        });
    }

    /// <summary>
    /// What to pack for a file of the Expansion: the fixed copy (kept in <paramref name="cacheDirectory"/>, one per
    /// version) for <see cref="TitlePath"/>, the file itself for any other or for a version without fixes.
    /// </summary>
    public static ModContent ForRom(ModContent content, string cacheDirectory)
    {
        if (!string.Equals(content.TitlePath, TitlePath, StringComparison.OrdinalIgnoreCase))
            return content;
        if (Apply(File.ReadAllBytes(content.LocalPath)) is not { } fixedBytes)
            return content;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fixedBytes));
        string path = Path.Combine(cacheDirectory, hash[..16] + ".cro");
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(fixedBytes))
        {
            Directory.CreateDirectory(cacheDirectory);
            File.WriteAllBytes(path, fixedBytes);
        }
        return content with { LocalPath = path, Sha256 = hash };
    }
}
