using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pokemanager.App.Resources;
using Pokemanager.App.Services;
using Pokemanager.Model.Data;
using Pokemanager.Model.Dump;
using Pokemanager.Model.Editing;
using Pokemanager.Model.Edits;

namespace Pokemanager.App.ViewModels;

/// <summary>
/// One trainer: the record (AI, bag, class, battle type, money) and the team. What each generation actually stores is
/// not hidden — the Generation 6 IVs byte and the Generation 7 IVs, EVs and nature are shown only where they exist.
/// </summary>
public sealed partial class TrainerDetailViewModel : ObservableObject
{
    private const string T = GameTables.Trainers;
    private readonly EditorViewModel editor;
    private readonly EditorSession session;
    private readonly GameNames names;
    private readonly PokemonSprites sprites;

    public int Id { get; }
    public int Generation { get; }
    public bool IsGen6 => Generation == 6;
    public bool IsGen7 => Generation == 7;

    /// <summary>A record the application could not parse: shown, but not editable.</summary>
    public bool IsUnreadable { get; }

    public string Number => $"#{Id:000}";
    public string Title => names.TrainerLabel(Id, session.GetInt(T, Id, "class"));

    /// <summary>Bits 0-2 as one list; see <see cref="AiLevelFieldViewModel"/> for why it is not three check boxes.</summary>
    public AiLevelFieldViewModel AiLevel { get; }

    /// <summary>The bits that are not the level: "uses items", and in Generation 7 the four the game added.</summary>
    public IReadOnlyList<BitFieldViewModel> AiFlags { get; }
    public IReadOnlyList<FieldViewModel> Record { get; }
    public IReadOnlyList<ChoiceFieldViewModel> Bag { get; }
    public IntFieldViewModel Count { get; }
    public ObservableCollection<TrainerMemberViewModel> Members { get; } = [];

    public TrainerDetailViewModel(EditorViewModel editor, EditorSession session, GameNames names, PokemonSprites sprites, int id)
    {
        this.editor = editor;
        this.session = session;
        this.names = names;
        this.sprites = sprites;
        Id = id;
        Generation = session.Current.Title.Generation();
        IsUnreadable = id < session.Current.Trainers.Length && session.Current.Trainers[id].Unreadable;

        // Bits 0-2 are the level and go in one list. Of the rest, Generation 6 only ever uses bit 7 (measured on the
        // real dump, docs/game-ai.md), so the four Generation 7 bits are not offered where they do nothing. Bit 3
        // (doubles) is left out on purpose: the record's battle type already says whether the fight is a double one.
        AiLevel = new AiLevelFieldViewModel(session, T, id, "ai", Strings.Ai_Level);
        int[] bits = IsGen6 ? [7] : [4, 5, 6, 7];
        AiFlags = [.. bits.Select(b => new BitFieldViewModel(session, T, id, "ai", AiName(b), b, Strings.Ai_Tip))];

        Record =
        [
            new ChoiceFieldViewModel(session, T, id, "class", Strings.Trainer_Class, names.TrainerClasses),
            new ChoiceFieldViewModel(session, T, id, "battleType", Strings.Trainer_BattleType, BattleTypes),
            new IntFieldViewModel(session, T, id, "money", Strings.Trainer_MoneyRate, 0, 255),
        ];
        Bag =
        [
            .. Enumerable.Range(1, 4).Select(n => new ChoiceFieldViewModel(session, T, id, $"item{n}", string.Format(Strings.Trainer_BagSlot, n), names.ItemChoices)),
        ];
        Count = new IntFieldViewModel(session, T, id, "count", Strings.Trainer_TeamSize, 0, 6);
        Count.PropertyChanged += (_, _) => BuildTeam();

        // Generation 6 decides per trainer whether the entries carry their own moves and a held item; in Generation 7
        // they always do, so the check boxes would do nothing.
        Gen6Flags = IsGen6
            ?
            [
                new BoolFieldViewModel(session, T, id, "customMoves", Strings.Trainer_CustomMoves),
                new BoolFieldViewModel(session, T, id, "heldItems", Strings.Trainer_HeldItems),
                new BoolFieldViewModel(session, T, id, "flag", Strings.Trainer_Healer),
            ]
            : [new BoolFieldViewModel(session, T, id, "flag", Strings.Trainer_Flag)];

        foreach (var field in AiFlags.Cast<FieldViewModel>().Append(AiLevel).Concat(Record))
            field.PropertyChanged += (_, _) => NotifyHeader();
        foreach (var field in Gen6Flags)
            field.PropertyChanged += (_, _) =>
            {
                NotifyHeader();
                foreach (var member in Members)
                    member.RefreshFlags();
            };

        BuildTeam();
    }

    public IReadOnlyList<BoolFieldViewModel> Gen6Flags { get; }

    /// <summary>The same order the record stores; Generation 7 calls them Singles, Doubles and Multi.</summary>
    private static IReadOnlyList<string> BattleTypes =>
        [Strings.Trainer_Single, Strings.Trainer_Double, Strings.Trainer_Multi, Strings.Trainer_BattleType3];

    /// <summary>Only the bits that are not the level reach here; bits 0-2 are <see cref="AiLevel"/>.</summary>
    private static string AiName(int bit) => bit switch
    {
        4 => Strings.Ai_NoWhiteout,
        5 => Strings.Ai_BattleRoyal,
        6 => Strings.Ai_PokeChange,
        _ => Strings.Ai_UseItem,
    };

    // ------------------------------------------------------------------ header

    private int Ai => session.GetInt(T, Id, "ai");

    public string AiText => string.Format(Strings.Ai_Value, Ai, AiFlagNames());

    private string AiFlagNames()
    {
        var set = new List<string>();
        if (AiLevel.SelectedIndex >= 0)
            set.Add(AiLevelFieldViewModel.Labels[AiLevel.SelectedIndex]);
        set.AddRange(AiFlags.Where(f => f.IsSet).Select(f => f.Label));
        return set.Count == 0 ? Strings.Ai_None : string.Join(" + ", set);
    }

    /// <summary>
    /// Grey with no flags, blue with the basic one, amber with two, red with the three the game gives its gym leaders.
    /// A rough "how hard is this trainer meant to be", not a claim about what the flags do.
    /// </summary>
    public IBrush AiBrush => AiColor(Ai);

    /// <inheritdoc cref="AiBrush"/>
    public static IBrush AiColor(int ai) => new SolidColorBrush(Color.Parse((ai & 0x07) switch
    {
        0 => "#8C888C",
        1 => "#3A7BD5",
        3 or 5 => "#E8A33D",
        7 => "#C92112",
        _ => "#6B4FA8",
    }));

    public string TeamText => string.Format(Strings.Trainer_TeamCount, Count.Value ?? 0);

    private void NotifyHeader()
    {
        foreach (string property in new[] { nameof(AiText), nameof(AiBrush), nameof(Title), nameof(IsModified), nameof(TeamText) })
            OnPropertyChanged(property);
    }

    // ------------------------------------------------------------------ team

    private void BuildTeam()
    {
        int count = Math.Clamp((int)(Count.Value ?? 0), 0, 6);
        while (Members.Count > count)
            Members.RemoveAt(Members.Count - 1);
        while (Members.Count < count)
        {
            var member = new TrainerMemberViewModel(session, names, sprites, Id, Members.Count, Generation, editor.BuiltTrainer)
            {
                Select = Pick,
                IsPicked = m => ReferenceEquals(m, SelectedMember),
            };
            member.Changed += NotifyHeader;
            Members.Add(member);
        }
        if (SelectedMember is null || !Members.Contains(SelectedMember))
            Pick(Members.FirstOrDefault());
        NotifyHeader();
    }

    /// <summary>
    /// The team member whose data the right side shows (2026-11-10, user: the team as a party of two columns of three,
    /// the data of the one picked next to it, so there is less to scroll).
    /// </summary>
    public TrainerMemberViewModel? SelectedMember
    {
        get;
        private set
        {
            var old = field;
            if (SetProperty(ref field, value))
            {
                old?.NotifySelection();
                value?.NotifySelection();
            }
        }
    }

    private void Pick(TrainerMemberViewModel? member) => SelectedMember = member;

    // ------------------------------------------------------------------ presets and revert

    /// <summary>The value the three IV buttons write, in IVs (0-31) for either generation.</summary>
    public int TeamIvs
    {
        get => teamIvs;
        set
        {
            teamIvs = Math.Clamp(value, 0, TrainerIvs.Max);
            OnPropertyChanged(nameof(TeamIvs));
            OnPropertyChanged(nameof(TeamIvsHint));
        }
    }

    private int teamIvs = TrainerIvs.Max;

    /// <summary>In Generation 6 the number really written is a byte: show it, since the game's own values are bytes.</summary>
    public string TeamIvsHint => IsGen6 ? string.Format(Strings.Trainer_IvsByteHint, TrainerIvs.ToByte(TeamIvs)) : "";

    [RelayCommand]
    private void ApplyIvs() => WriteIvs(TeamIvs, string.Format(Strings.Trainer_IvsUndo, Title, TeamIvs));

    /// <summary>Every team member to the highest the game can store.</summary>
    [RelayCommand]
    private void MaxIvs() => WriteIvs(TrainerIvs.Max, string.Format(Strings.Trainer_MaxIvsUndo, Title));

    /// <summary>Back to 0, which is what an ordinary trainer of the game has.</summary>
    [RelayCommand]
    private void ClearIvs() => WriteIvs(0, string.Format(Strings.Trainer_ClearIvsUndo, Title));

    private void WriteIvs(int ivs, string label)
    {
        using (editor.BeginBatch(label))
        {
            foreach (var member in Members)
                member.SetIvs(ivs);
        }
        foreach (var member in Members)
            member.RefreshAll();
        NotifyHeader();
    }

    public bool IsModified => session.IsModified(T, Id);

    /// <summary>
    /// The whole team drawn again by the randomizer's trainer options (2026-11-13, user: "al azar" as for the wild
    /// Pokémon, also with the team hidden): <see cref="TrainerReroll"/> picks the Pokémon, then this kind of trainer's
    /// mega and Z-crystal rule is applied at once (<see cref="BattleSafety.FixOne"/>), so what is stored is already what
    /// the ROM gets. One undo step; nothing is named, so a hidden team stays hidden.
    /// </summary>
    [RelayCommand]
    private void Reroll()
    {
        var data = session.Current;
        if (IsUnreadable || Id >= data.Trainers.Length || data.Trainers[Id].Count == 0)
            return;
        var title = data.Title;
        var stored = data.Trainers[Id];
        var trainer = Trainer.Read(title, stored.WriteData().ToArray(), stored.WriteTeam().ToArray());
        UprOptionViewModel? Option(string name) => editor.Randomizer.Options.Option(name);
        var rules = new TrainerRerollRules(
            SimilarStrength: Option("TrainersUsePokemonOfSimilarStrength")?.BoolValue ?? false,
            NoLegendaries: Option("TrainersBlockLegendaries")?.BoolValue ?? true,
            KeepTheme: Option("TrainersMod") is not { IsChoice: true } mod || mod.SerializedValue.Contains("THEMED"),
            FullyEvolvedFrom: Option("TrainersForceFullyEvolved")?.BoolValue == true ? (int)(Option("TrainersForceFullyEvolvedLevel")?.IntValue ?? 30) : null,
            NoEarlyWonderGuard: Option("TrainersBlockEarlyWonderGuard")?.BoolValue ?? false);
        int builtLevel = editor.BuiltTrainer(Id)?.Team.LastOrDefault()?.Level ?? trainer.Team.Last().Level;
        int lastSpecies = Math.Min(data.LastSpecies, names.Species.Count - 1);
        if (TrainerReroll.Reroll(data, trainer, rules, Random.Shared, lastSpecies) == 0)
            return;
        BattleSafety.FixOne(data, trainer, session.Project.Tweaks.TrainerItems.For(TrainerRoles.DifficultyOf(title, Id)), Id, builtLevel);

        using (editor.BeginBatch(string.Format(Strings.Trainer_RerollUndo, Title)))
        {
            foreach (var (field, value) in GameTables.TrainerValues(trainer))
                if (session.GetInt(T, Id, field) != value)
                    session.SetInt(T, Id, field, value);
        }
        foreach (var field in AiFlags.Cast<FieldViewModel>().Append(AiLevel).Concat(Record).Concat(Bag).Concat(Gen6Flags).Append(Count))
            field.Refresh();
        BuildTeam();
        foreach (var member in Members)
            member.RefreshAll();
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void Revert()
    {
        session.Revert(T, Id);
        foreach (var field in AiFlags.Cast<FieldViewModel>().Append(AiLevel).Concat(Record).Concat(Bag).Concat(Gen6Flags).Append(Count))
            field.Refresh();
        BuildTeam();
        foreach (var member in Members)
            member.RefreshAll();
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>One Pokémon of a trainer's team, addressed as <c>p1.</c> … <c>p6.</c> in the trainer table.</summary>
public sealed class TrainerMemberViewModel : ObservableObject, IMonCard
{
    // ------------------------------------------------------------------ as a party card (IMonCard)

    internal Action<TrainerMemberViewModel>? Select { get; init; }
    internal Func<TrainerMemberViewModel, bool>? IsPicked { get; init; }

    string IMonCard.Name => SpeciesName;
    public string GenderText => "";
    public bool IsShiny => false;
    public bool IsEgg => false;
    public bool IsEmpty => false;
    public bool HasProblem => false;
    public string Tooltip => string.Join(" · ", new[] { SpeciesName, LevelText, IsLegendary ? Strings.Trainer_TagLegendary : "", IsMega ? Strings.Trainer_TagMega : "" }.Where(t => t != ""));

    /// <summary>
    /// Whether it holds its own Mega Stone (or Kyogre's / Groudon's orb), so it is the team's mega in battle, and whether
    /// it is a legendary (2026-11-24, user: "how do I see that the trainers' legendaries can be megas").
    /// </summary>
    public bool IsMega => BattleSafety.IsOwnStone(session.Current, ShownSpecies, ShownItem);

    public bool IsLegendary => Legendaries.Contains(ShownSpecies);
    public bool IsSelected => IsPicked?.Invoke(this) == true;

    private int ShownItem => BuiltMember?.Item ?? session.GetInt(T, trainer, prefix + "item");
    public Bitmap? ItemIcon => PkhexImages.Item(ShownItem);
    public bool HasItem => ShownItem > 0;

    public IReadOnlyList<TypeChip> TypeChips
    {
        get
        {
            var (t1, t2) = Types;
            TypeChip Chip(int t) => new(t >= 0 && t < names.Types.Count ? names.Types[t] : "?", TypeColors.Background(t), TypeColors.Foreground(t));
            return t1 == t2 ? [Chip(t1)] : [Chip(t1), Chip(t2)];
        }
    }

    private IRelayCommand? selectCommand;
    public IRelayCommand SelectCommand => selectCommand ??= new RelayCommand(() => Select?.Invoke(this));

    internal void NotifySelection() => OnPropertyChanged(nameof(IsSelected));

    private const string T = GameTables.Trainers;
    private readonly EditorSession session;
    private readonly GameNames names;
    private readonly PokemonSprites sprites;
    private readonly int trainer;
    private readonly string prefix;

    /// <summary>Raised when something that the trainer's header shows has changed.</summary>
    public event Action? Changed;

    public int Slot { get; }
    public int Generation { get; }
    public bool IsGen6 => Generation == 6;
    public bool IsGen7 => Generation == 7;

    /// <summary>"Pokémon 1", and the held item the ROM gives it when it has one (a Mega Stone, a Z-crystal…).</summary>
    public string Header => string.Join(" · ", new[]
    {
        string.Format(Strings.Trainer_Slot, Slot + 1),
        BuiltPosition is { } at ? string.Format(Strings.Trainer_BuiltPosition, at) : "",
        BuiltMember is { Item: > 0 } m && m.Item < names.Items.Count ? names.Items[m.Item] : "",
    }.Where(x => x != ""));

    /// <summary>
    /// Generation 6 trainers whose entries do not carry their own moves: what is written here is stored but the game
    /// fills the moves from the learnset instead, so the warning says so rather than letting the user edit into a void.
    /// </summary>
    public bool MovesIgnored => session.GetInt(T, trainer, "customMoves") == 0;

    /// <summary>Same for the held item.</summary>
    public bool ItemIgnored => session.GetInt(T, trainer, "heldItems") == 0;

    public ChoiceFieldViewModel Species { get; }
    public IntFieldViewModel Form { get; }
    public IntFieldViewModel Level { get; }
    public ChoiceFieldViewModel Ability { get; }
    public ChoiceFieldViewModel Gender { get; }
    public ChoiceFieldViewModel Item { get; }
    public IReadOnlyList<ChoiceFieldViewModel> Moves { get; }

    /// <summary>Generation 6: the single byte the game turns into the six IVs (0–255).</summary>
    public IntFieldViewModel IvByte { get; }

    /// <summary>Generation 7: the six IVs and the six EVs, plus the nature.</summary>
    public IReadOnlyList<IntFieldViewModel> Ivs { get; }
    public IReadOnlyList<IntFieldViewModel> Evs { get; }
    public ChoiceFieldViewModel Nature { get; }

    private readonly Func<int, Trainer?>? built;

    public TrainerMemberViewModel(EditorSession session, GameNames names, PokemonSprites sprites, int trainer, int slot, int generation,
        Func<int, Trainer?>? built = null)
    {
        this.built = built;
        this.session = session;
        this.names = names;
        this.sprites = sprites;
        this.trainer = trainer;
        Slot = slot;
        Generation = generation;
        prefix = $"p{slot + 1}.";

        // Species, form, level and held item show what the ROM will have (2026-11-10, user: "Audinita en la ROM" → put
        // the item itself in the field); a hand edit is shown, and kept by the build, instead.
        Species = new ChoiceFieldViewModel(session, T, trainer, prefix + "species", Strings.Trainer_Species, names.Species) { Shown = () => BuiltMember?.Species };
        Form = new IntFieldViewModel(session, T, trainer, prefix + "form", Strings.Trainer_Form, 0, 30) { Shown = () => BuiltMember?.Form };
        Level = new IntFieldViewModel(session, T, trainer, prefix + "level", Strings.Trainer_Level, 1, 100) { Shown = () => BuiltMember?.Level };
        Ability = Choice("ability", Strings.Trainer_Ability, AbilitySlots);
        Gender = Choice("gender", Strings.Trainer_Gender, Genders);
        Item = new ChoiceFieldViewModel(session, T, trainer, prefix + "item", Strings.Trainer_Item, names.ItemChoices) { Shown = () => BuiltMember?.Item };
        Moves = [.. Enumerable.Range(1, 4).Select(n => Choice($"move{n}", string.Format(Strings.Trainer_Move, n), names.MoveChoices))];
        IvByte = Int("ivs", Strings.Trainer_IvByte, 0, 255);
        string[] stats = ["Hp", "Atk", "Def", "Spa", "Spd", "Spe"];
        Ivs = [.. stats.Select((s, i) => Int("iv" + s, StatLabels[i], 0, 31))];
        Evs = [.. stats.Select((s, i) => Int("ev" + s, StatLabels[i], 0, 252))];
        Nature = Choice("nature", Strings.Trainer_Nature, names.Natures);

        Species.PropertyChanged += (_, _) => Refresh();
        Form.PropertyChanged += (_, _) => Refresh();
        Level.PropertyChanged += (_, _) => Refresh();
        Item.PropertyChanged += (_, _) => RefreshBuilt();
        IvByte.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IvByteText));
    }

    private ChoiceFieldViewModel Choice(string field, string label, IReadOnlyList<string> options) =>
        new(session, T, trainer, prefix + field, label, options);

    private IntFieldViewModel Int(string field, string label, int min, int max) =>
        new(session, T, trainer, prefix + field, label, min, max);

    /// <summary>pk3DS's reading: 0 lets the game pick between the first two, then ability 1, ability 2 and the hidden one.</summary>
    private static IReadOnlyList<string> AbilitySlots =>
        [Strings.Trainer_AbilityAny, Strings.Trainer_Ability1, Strings.Trainer_Ability2, Strings.Trainer_AbilityHidden];

    private static IReadOnlyList<string> Genders => [Strings.Trainer_GenderAuto, Strings.Trainer_GenderMale, Strings.Trainer_GenderFemale, Strings.Trainer_GenderAuto];

    private static IReadOnlyList<string> StatLabels =>
        [Strings.Stat_HP, Strings.Stat_Atk, Strings.Stat_Def, Strings.Stat_SpA, Strings.Stat_SpD, Strings.Stat_Spe];

    // ------------------------------------------------------------------ header of the card

    private int SpeciesId => session.GetInt(T, trainer, prefix + "species");

    // The card's header is the Pokémon as the ROM will have it (2026-11-10, user: a Mega Venusaur at level 6 in the
    // editor that the build turns into a plain Venusaur at 10); the fields below are what the project stores.
    private int ShownSpecies => BuiltMember?.Species ?? SpeciesId;
    private int ShownForm => BuiltMember?.Form ?? session.GetInt(T, trainer, prefix + "form");

    public string SpeciesName => ShownSpecies >= 0 ? EntryName(ShownSpecies, ShownForm) : "—";
    public string LevelText => string.Format(Strings.Trainer_LevelShort, BuiltMember?.Level ?? session.GetInt(T, trainer, prefix + "level"));
    public Bitmap? Icon => sprites.For(ShownSpecies, ShownForm);

    public IBrush TypeBackground => Types is var (t1, t2) ? TypeColors.Background(t1, t2) : Brushes.Transparent;
    public IBrush TypeForeground => Types is var (t, _) ? TypeColors.Foreground(t) : Brushes.Black;

    /// <summary>The types of the species as the ROM has them now, so a randomized game shows its own.</summary>
    private (int, int) Types
    {
        get
        {
            var personal = session.Current.Personal;
            int row = ShownForm == 0 ? ShownSpecies : PersonalIndex.Of(session.Current).Row(ShownSpecies, ShownForm);
            int index = row >= 0 && row < personal.Length ? row : ShownSpecies >= 0 && ShownSpecies < personal.Length ? ShownSpecies : 0;
            var entry = personal[index];
            return (entry.Types[0], entry.Types[1]);
        }
    }

    /// <summary>"150 ≈ IVs 18": the byte as pk3DS reads it (value / 8), so the number means something to the user.</summary>
    public string IvByteText => string.Format(Strings.Trainer_IvByteHint, session.GetInt(T, trainer, prefix + "ivs") / 8);

    /// <summary>Which ability the chosen slot is for this species, with the ROM's current abilities.</summary>
    public string AbilityHint
    {
        get
        {
            var personal = session.Current.Personal;
            if (SpeciesId <= 0 || SpeciesId >= personal.Length)
                return "";
            int[] abilities = personal[SpeciesId].Abilities;
            int slot = session.GetInt(T, trainer, prefix + "ability");
            int ability = slot switch { 1 => abilities[0], 2 => abilities[1], 3 => abilities[2], _ => abilities[0] };
            string name = ability >= 0 && ability < names.Abilities.Count ? names.Abilities[ability] : "?";
            if (slot != 0)
                return name;
            // Species whose two slots hold the same ability: saying it twice reads like a mistake.
            string first = names.Abilities[abilities[0]], second = names.Abilities[abilities[1]];
            return first == second ? first : string.Format(Strings.Trainer_AbilityAnyHint, first, second);
        }
    }

    private void Refresh()
    {
        foreach (string property in new[] { nameof(SpeciesName), nameof(LevelText), nameof(Icon), nameof(TypeBackground), nameof(TypeForeground), nameof(AbilityHint), nameof(IsMega), nameof(IsLegendary) })
            OnPropertyChanged(property);
        RefreshBuilt();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ as the build writes it (issue #2)

    /// <summary>This member as the ROM will have it, or null when the build changes nothing the card shows.</summary>
    /// <remarks>
    /// The build may move Pokémon (the mega goes last), so the member is looked for by its species — the card stays the
    /// stored slot its fields edit — and only a Pokémon the build replaced falls back to the same position (2026-11-26,
    /// user: the card headed "Slowking" showed and edited Venusaur's gender, the Pokémon stored in that slot).
    /// </remarks>
    private TrainerMon? BuiltMember
    {
        get
        {
            if (built?.Invoke(trainer) is not { } t || Slot >= t.Count)
                return null;
            var team = t.Team.ToList();
            int count = Math.Min(team.Count, session.GetInt(T, trainer, "count") is > 0 and var c ? c : team.Count);
            // The n-th of a species in the stored team is the n-th of it in the built one; the members the build
            // replaced (2026-11-26: the mod's Slowking) take, in order, the built ones nobody matched — not the one in
            // their position, which may be someone moved there (user: "Nanu has two Mega Venusaur").
            var matched = new TrainerMon?[count];
            var taken = new HashSet<TrainerMon>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < count; i++)
            {
                int species = session.GetInt(T, trainer, $"p{i + 1}.species");
                if (team.FirstOrDefault(m => m.Species == species && !taken.Contains(m)) is { } m)
                {
                    matched[i] = m;
                    taken.Add(m);
                }
            }
            var left = new Queue<TrainerMon>(team.Where(m => !taken.Contains(m)));
            for (int i = 0; i < count; i++)
                matched[i] ??= left.Count > 0 ? left.Dequeue() : null;
            return Slot < count ? matched[Slot] : team[Slot];
        }
    }

    /// <summary>Where the build puts this Pokémon (1-based), when it is not where it is stored.</summary>
    public int? BuiltPosition => built?.Invoke(trainer) is { } t && BuiltMember is { } m && t.Team.ToList().IndexOf(m) is var i and >= 0 && i != Slot ? i + 1 : null;

    private string EntryName(int species, int form)
    {
        int row = form == 0 ? species : PersonalIndex.Of(session.Current).Row(species, form);
        return row >= 0 && row < names.PersonalEntries.Count ? names.PersonalEntries[row]
            : species >= 0 && species < names.Species.Count ? names.Species[species] : $"#{species}";
    }

    private bool refreshingBuilt;

    public void RefreshBuilt()
    {
        if (refreshingBuilt)
            return;
        refreshingBuilt = true;
        try
        {
            foreach (var field in new FieldViewModel[] { Species, Form, Level, Item })
                field.Refresh();
            foreach (string property in new[] { nameof(Header), nameof(SpeciesName), nameof(LevelText), nameof(Icon),
                         nameof(TypeBackground), nameof(TypeForeground), nameof(AbilityHint), nameof(ItemIcon), nameof(HasItem),
                         nameof(TypeChips), nameof(Tooltip), nameof(IsMega), nameof(IsLegendary) })
                OnPropertyChanged(property);
        }
        finally
        {
            refreshingBuilt = false;
        }
    }

    /// <summary>
    /// The member's IVs, 0-31, whichever way its generation stores them (the Generation 6 byte is converted). Returns
    /// how many values changed, and <paramref name="onlyRaise"/> leaves alone what is already better.
    /// </summary>
    public int SetIvs(int ivs, bool onlyRaise = false)
    {
        ivs = Math.Clamp(ivs, 0, TrainerIvs.Max);
        if (IsGen6)
        {
            int wanted = TrainerIvs.ToByte(ivs);
            if (IvByte.Value == wanted || (onlyRaise && IvByte.Value >= wanted))
                return 0;
            IvByte.Value = wanted;
            return 1;
        }
        int changed = 0;
        foreach (var iv in Ivs)
        {
            if (iv.Value == ivs || (onlyRaise && iv.Value >= ivs))
                continue;
            iv.Value = ivs;
            changed++;
        }
        return changed;
    }

    /// <summary>The IVs this member has now, 0-31 (the lowest of the six in Generation 7).</summary>
    public int CurrentIvs => IsGen6
        ? TrainerIvs.FromByte((int)(IvByte.Value ?? 0))
        : Ivs.Min(iv => (int)(iv.Value ?? 0));

    /// <summary>The best the game can store: the byte at 255 in Generation 6, 31 each in Generation 7.</summary>
    public void SetMaxIvs() => SetIvs(TrainerIvs.Max);

    /// <summary>The trainer's "own moves" / "held items" flags changed: the warnings follow them.</summary>
    public void RefreshFlags()
    {
        OnPropertyChanged(nameof(MovesIgnored));
        OnPropertyChanged(nameof(ItemIgnored));
    }

    public void RefreshAll()
    {
        foreach (var field in new FieldViewModel[] { Species, Form, Level, Ability, Gender, Item, IvByte, Nature }.Concat(Moves).Concat(Ivs).Concat(Evs))
            field.Refresh();
        OnPropertyChanged(string.Empty);
    }
}
