using pk3DS.Core.Structures;

namespace Pokemanager.Model.Data;

/// <summary>
/// The Z data of the moves a mod adds to Ultra Sun/Ultra Moon (2026-11-26, user: "can the mod's new moves be made
/// compatible with Z-moves?" → "type and power").
/// </summary>
/// <remarks>
/// Measured on the USUM Expansion: its 130 new damaging moves all carry Z data, but 67 point to another type's Z-move
/// (a Grass move turning into Tectonic Rage, the Ground one) and 85 have a Z power off the game's table, while the
/// game's own 399 follow both (21 deliberate exceptions in power). Each new damaging move gets the Z-move of its own
/// type (622 + 2 × type, the game's moves use the even one whatever the category) and the table's power; moves of
/// variable power (1) keep the mod's, and the game's own moves and the user's hand edits are left alone.
/// </remarks>
public static class ModZMoves
{
    /// <summary>The last move Ultra Sun/Ultra Moon ships with.</summary>
    public const int LastGameMove = 728;

    /// <summary>The Z power the game gives a move of this base power.</summary>
    public static int Power(int power) => power switch
    {
        <= 55 => 100,
        <= 65 => 120,
        <= 75 => 140,
        <= 85 => 160,
        <= 95 => 175,
        <= 100 => 180,
        <= 110 => 185,
        <= 125 => 190,
        <= 130 => 195,
        _ => 200,
    };

    /// <summary>Fixes the packed move entries in place; returns how many changed.</summary>
    public static int Fix(byte[][] moves, IReadOnlySet<int> handEdited)
    {
        int changed = 0;
        for (int id = LastGameMove + 1; id < moves.Length; id++)
        {
            if (handEdited.Contains(id) || moves[id].Length < 0x28)
                continue;
            var move = new Move7(moves[id]);
            if (move.Category == 0 || move.Power == 0 || move.ZMove == 0 || move.Type > 17)
                continue;
            int zMove = 622 + 2 * move.Type;
            int zPower = move.Power > 1 ? Power(move.Power) : move.ZPower;
            if (move.ZMove == zMove && move.ZPower == zPower)
                continue;
            move.ZMove = zMove;
            move.ZPower = zPower;
            moves[id] = move.Write().ToArray();
            changed++;
        }
        return changed;
    }
}
