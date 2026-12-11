using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.StartKit;

/// <summary>
/// The starting kit: a character's first login is fully equipped, and starts with gold.
///
/// What a new character gets, in every equipment slot:
/// * **Seven-League Step** in the boots — movement speed from the start, as its own text says;
/// * **Tabula Rasa** in the body armour — a seven-socketed white, the classic teaching item;
/// * **Goldrim** on the head — resistances to survive the first act with;
/// * **rares** everywhere else, with affixes suitable for the character's own minimum level: a level 1
///   character gets level 1 affixes, exactly the way a level 1 gem gives level 1 values
///   (<see cref="StartKitModule.AffixLevel"/>), and the bases suit the character's class — a wand for a
///   Witch, a bow for a Ranger, a sceptre for a Templar, a dagger for a Shadow, a sword for the rest;
/// * **gold** in the account's own, as <c>/set_gold</c> adds it.
///
/// Every base is one a level 1 character can actually wear: each needs no attributes at all
/// (ComponentAttributeRequirements is empty for the level-1 bases), and the affixes are checked the way the
/// game checks them before an item may be held — <c>ItemModStats.AttributeRequirements</c> against the
/// character's own class attributes — with a re-roll at half the cap when a tier asks for more than the
/// character has, and a plain base as the last resort. Nothing here is invented: the Gateway's own catalogs
/// roll it, so what it gives is what the data allows.
///
/// The three uniques are created by the Gateway's own unique catalog (<c>Game.ModDrop</c>, which the admin
/// item commands use), and the rares by its own roll at the chosen affix level; the gear then goes straight
/// into the equipment rows through <see cref="PlayerInventories.PlaceIncoming"/>, which saves it, and the
/// client is told with the inventory change the game itself sends. The character's stats are recomputed, so
/// the gear's life, defences and speed are what the panel shows.
///
/// The kit is given once per character — a flag in its own saved data — and <c>/startkit again</c> gives it
/// again, for a test or a re-roll. It is a module, so a league enables it in its <c>modules.json</c>.
/// </summary>
public sealed class StartKitModule : IModule
{
    /// <summary>What the module lets a league's players tune.</summary>
    sealed record Choices(bool Enabled, int Gold, int AffixLevel)
    {
        public static Choices Clamp(Choices value) => value with
        {
            Gold = Math.Clamp(value.Gold, 0, 2_000_000_000),
            AffixLevel = Math.Clamp(value.AffixLevel, 1, 25),
        };
    }

    // The three uniques, and where each goes. Everything else is a rare.
    const string BootsUnique = "Seven-League Step";
    const string BodyUnique = "Tabula Rasa";
    const string HelmetUnique = "Goldrim";

    // The rares: the base for each slot, as BaseItemTypes ids. The weapon is the class's, below.
    const string GlovesBase = "Metadata/Items/Armours/Gloves/GlovesStr1";      // Iron Gauntlets
    const string BeltBase = "Metadata/Items/Belts/BeltAbyss";                 // Stygian Vise
    const string AmuletBase = "Metadata/Items/Amulet/AmuletVictor1";          // Jet Amulet
    const string RingBase = "Metadata/Items/Rings/MirrorRing";                // Ring

    // The level-1 bases of each class's weapon, so a fresh character holds what its class can use.
    static readonly Dictionary<int, string> WeaponByClass = new()
    {
        [1] = "Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/OneHandMace1",  // Marauder: Driftwood Club
        [2] = "Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1",                  // Ranger: Crude Bow
        [3] = "Metadata/Items/Weapons/OneHandWeapons/Wands/Wand1",                // Witch: Driftwood Wand
        [4] = "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1",// Duelist: Rusted Sword
        [5] = "Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/Sceptre1",      // Templar: Driftwood Sceptre
        [6] = "Metadata/Items/Weapons/OneHandWeapons/Daggers/Dagger1",            // Shadow: Glass Shank
        [7] = "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1",// Scion: Rusted Sword
    };

    // This character's own saved data, so the kit is given once and survives a relogin.
    const string GivenKey = "startkit.given";

    Choices _choices = new(true, 1_000_000, 1);
    int _affixLevel = StartKitModule.StartingLevel;

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        string id = module.Manifest.Id;
        _choices = Choices.Clamp(module.Settings<Choices>());
        _affixLevel = _choices.AffixLevel;
        // A new character starts at level 3: the starter gear is rolled for what a level 3 character can wear,
        // which is what the kit's affix level matches.
        module.Lifetime.Own(GameEvents.CharacterCreated.Add(id, context =>
        {
            context.StartingLevel = Math.Clamp(context.StartingLevel ?? StartingLevel, 1, 100);
            return Task.CompletedTask;
        }));
        module.Lifetime.Own(GameEvents.PlayerEntered.Add(id, player => KitAsync(player, again: false)));
        module.Lifetime.Own(GameEvents.Command(id, "startkit",
            "/startkit [again] - give this character the starting gear and gold again (without: only once, on its first login)",
            (player, args) => KitAsync(player, again: args.Length > 0 && args[0].Equals("again", StringComparison.OrdinalIgnoreCase))));
        module.Log($"The starting kit is on: every new character starts at level {StartingLevel}, fully equipped, with gold.");
    }

    /// <summary>The level a new character starts at.</summary>
    public const int StartingLevel = 3;

    async Task KitAsync(Player player, bool again)
    {
        if (!_choices.Enabled) return;
        var store = WorldOf(player).CharacterData;
        if (!again && store.Get(GivenKey) is not null) return;
        store.Change(GivenKey, _ => "1");

        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;

        string answer = await GiveAsync(player).ConfigureAwait(false);
        if (answer.Length > 0 && player.Commands is { } commands) await commands.Reply(answer).ConfigureAwait(false);
    }

    /// <summary>Rolls the kit's rare and keeps it wearable: the affix pool is capped at the level the character's
    /// gear may carry, an implicit above that cap is dropped (the Jet Amulet's all-resistances implicit is a
    /// level 16 mod on a level 1 base), and if what came out still asks for more strength, dexterity or
    /// intelligence than the character has it is rolled again with half the cap. An item that still does not
    /// fit keeps no explicits at all: a plain base is always wearable, and an unwearable item is worse than a
    /// boring one.</summary>
    static Item Wearable(ItemCatalog catalog, ItemRolls rolls, Random rng, Item item, ItemCatalog.BaseType type,
        int str, int dex, int intel, int cap)
    {
        int try_ = cap;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var rolled = rolls.Roll(item, ItemRarity.Rare, rng, allow: m => m.Level <= try_);
            var wear = WithoutHighLevelImplicits(rolled, catalog, try_);
            if (Fits(catalog, wear, type, str, dex, intel)) return wear;
            try_ = Math.Max(1, try_ / 2);
        }
        // Nothing legal at this level: the base by itself, which needs nothing.
        return item with { Mods = item.Mods.Where(m => m.Section != ModSection.Explicit).ToList() };
    }

    /// <summary>Whether the character's own attributes meet this item's, as the Gateway works them out.</summary>
    static bool Fits(ItemCatalog catalog, Item item, ItemCatalog.BaseType type, int str, int dex, int intel)
    {
        var (needStr, needDex, needInt) = ItemModStats.AttributeRequirements(catalog, item, type);
        return needStr <= str && needDex <= dex && needInt <= intel;
    }

    /// <summary>The same item with every implicit above the cap dropped, so nothing in the kit asks for a level a
    /// new character does not have. Explicits and enchants are left exactly as they are.</summary>
    static Item WithoutHighLevelImplicits(Item item, ItemCatalog catalog, int cap)
    {
        if (item.Mods.Count == 0) return item;
        var kept = new List<ItemMod>(item.Mods.Count);
        foreach (var m in item.Mods)
        {
            if (m.Section is not (ModSection.Implicit or ModSection.Enchant)) { kept.Add(m); continue; }
            if (catalog.Mods.ByHash(m.Hash) is { Level: int level } && level > cap) continue;
            kept.Add(m);
        }
        return kept.Count == item.Mods.Count ? item : item with { Mods = kept };
    }

    /// <summary>The kit itself: every slot's item, and the gold. Returns what to say back ("" when refused).</summary>
    async Task<string> GiveAsync(Player player)
    {
        var items = ItemsOf(player);
        var rolls = RollsFor(player);
        var rng = AreaRng(player);
        var packets = new List<byte>();
        var fitted = new List<string>();

        // Boots, body and head are the three uniques; the rest are rares at the chosen affix level.
        var plan = new List<(byte Row, string Query, bool Rare)>
        {
            (PlayerInventories.Boots, BootsUnique, false),
            (PlayerInventories.BodyArmour, BodyUnique, false),
            (PlayerInventories.Helmet, HelmetUnique, false),
            (PlayerInventories.Gloves, GlovesBase, true),
            (PlayerInventories.Belt, BeltBase, true),
            (PlayerInventories.Amulet, AmuletBase, true),
            (PlayerInventories.Ring1, RingBase, true),
            (PlayerInventories.Ring2, RingBase, true),
        };
        // The weapon is the class's own: a wand for a Witch, a bow for a Ranger, and so on.
        if (WeaponByClass.TryGetValue(SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId, out string? weapon))
            plan.Add((PlayerInventories.Weapon1, weapon, true));

        // A level 1 character's own attributes, which every piece of the kit has to be wearable by. Every level-1
        // base needs no attributes at all (ComponentAttributeRequirements is empty for them), so the check is
        // about what the affixes ask for: a tier that needs strength a Witch does not have makes the item
        // unwearable however low its level is.
        var @class = SkillsFor(player).ClassFor(player.Character.ClassRow);
        int str = @class.Strength, dex = @class.Dexterity, intel = @class.Intelligence;
        var catalog = ItemsFor(player);

        foreach (var (row, query, rare) in plan)
        {
            // The Gateway's own drop builder, as the admin item commands use it: a unique by its name, a base
            // by its id, at the item level the kit's gear is for.
            if (ModDrop(player, query, 1) is not { } drop) continue;
            Item item = drop.Item with { Identified = true };
            if (rare && drop.Type.Components.Contains("Mods"))
                item = Wearable(catalog, rolls, rng, item, drop.Type, str, dex, intel, _choices.AffixLevel);

            if (items.PlaceIncoming(row, 0, 0, item, ShapeOf, out _) is not { Placed: { } put })
            {
                // The slot is not empty: this character already wears something, so the kit's item stays out.
                continue;
            }
            uint inventory = PlayerInventories.InventoryId(row);
            packets.AddRange(InstanceItems.InventoryChange(inventory, items.NextRevision(row), [], [put]));
            fitted.Add($"{catalog.ByHash(put.Item.TypeHash)?.Name ?? query} (ilvl {put.Item.ItemLevel})");
        }

        if (packets.Count > 0)
            await Send(player, [.. packets], "0x00bf starting kit equipment").ConfigureAwait(false);

        // The gold, in the account's own, exactly as /set_gold adds it.
        uint gold = 0;
        if (_choices.Gold > 0) gold = PersonalStashOf(player).AddGold(_choices.Gold);

        // The new gear changes the character's defences and life: the panel has to say so.
        RecomputePoolsAndSpeed(player);
        await SendCharacterStats(player, PlayerStatChange.Build).ConfigureAwait(false);

        return fitted.Count == 0
            ? "The starting kit could not fit anything: your equipment slots are not empty."
            : $"Starting kit: {string.Join(", ", fitted)} and {gold:N0} gold.";
    }
}