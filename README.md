# StartKit

A LocalExile **module**: a new character's first login is fully equipped, and starts with gold.

It lives in `Modules/Core/Player/StartKit/`, which is where a LocalExile module goes. Copy that folder into your
LocalExile tree, add `Core/Player/StartKit` to the `modules.json` of the leagues that should have it, and
restart the Gateway — a league's module list is read once at startup.

| Path | |
|---|---|
| `Modules/Core/Player/StartKit/StartKitModule.cs` | the module |
| `Modules/Core/Player/StartKit/bin/startkit.dll` | the compiled module, ready to drop in |
| `Modules/Core/Player/StartKit/module.json` | its manifest: id `StartKit`, depends on `Game`, `bin/startkit.dll` |
| `Modules/Core/Player/StartKit/settings.json` | what a league's players can tune |
| `Modules/Core/Player/StartKit/StartKit.csproj` | to rebuild it |

Author S1CKGAMIN. Version 1.0.0.

---

## 1. What a new character gets

| Slot | Item | |
|---|---|---|
| Boots | **Seven-League Step** | movement speed from the start, as its own text promises |
| Body armour | **Tabula Rasa** | a seven-socketed white, the classic teaching item |
| Helmet | **Goldrim** | resistances, so the first act is survivable |
| Gloves, belt, amulet, two rings | **rares** | rolled with affixes suitable for the character's own minimum level |
| Weapon | a **rare** of the class's own level-1 base | a wand for a Witch, a bow for a Ranger, a sceptre for a Templar, a dagger for a Shadow, a sword for Marauder, Duelist and Scion |
| Gold | **1,000,000** in the account's own | as `/set_gold` adds it |

The rares are rolled at the configured affix level: a character of level 1 gets level 1 affixes — the weakest
tiers of each modifier — exactly the way a level 1 gem gives level 1 values.

The kit is given **once per character** (a flag in the character's own saved data), and the chat line names
everything that fitted: `Starting kit: Seven-League Step (ilvl 1), Tabula Rasa (ilvl 1), ... and 1,000,000 gold.`

## 2. A level 1 character can wear all of it

Every base is one a level 1 character can actually equip:

- **each level-1 base needs no attributes at all.** In the game's own data
  (`ComponentAttributeRequirements`) every level-1 base — Iron Gauntlets, Stygian Vise, Jet Amulet, Ring,
  Plate Vest, Iron Hat, Iron Greaves — requires zero strength, dexterity and intelligence. The dexterity and
  intelligence versions of those bases (Leather Gloves, Wool Gloves, Ra whide Boots, Leather Shoes, Shabby
  Jerkin, Vestment, Leather Cap) do not exist at item level 1 in this data; they start at 2. So at level 1 there
  is one base per slot and any class can wear all of it.
- **the affixes are checked the way the game checks them.** Before an item may be held, the Gateway works out
  its attribute requirements — `ItemModStats.AttributeRequirements` — from the base's requirement plus the
  mods' own requirement stats and their percentage modifiers. The module checks the finished item against the
  character's own **class attributes**; a tier that asks for more strength than a Witch has is re-rolled at half
  the cap, and after three attempts the item keeps no explicits at all. A plain base is always wearable, and an
  unwearable item is worse than a boring one.
- **an implicit above the cap is dropped.** A base's implicit arrives whatever its own level is: the Jet
  Amulet's all-resistances implicit is a **level 16** mod, which is what made an amulet ask for a level a fresh
  character does not have. Every implicit above the cap goes rather than the character being told they do not
  meet the level; raise `affixLevel` and it comes back with the rest.
- nothing is invented. The Gateway's own unique catalog creates the three uniques and its own `ItemRolls` rolls
  the rares, so what the kit gives is what the data allows.

## 3. Settings

`settings.json`, whose values a player's own `data/modules/startkit.json` overrides:

| Setting | Values | Default | |
|---|---|---|---|
| `enabled` | true/false | true | whether a first login gets the kit at all |
| `gold` | 0..2,000,000,000 | 1,000,000 | the starting gold, as `/set_gold` adds it |
| `affixLevel` | 1..25 | 1 | the level of the affixes the rares are rolled with — and the cap the legality check enforces |

## 4. Commands

| Command | |
|---|---|
| `/startkit` | give the kit to this character if it has not had it |
| `/startkit again` | give it again, whatever the flag says |

A slot that already holds something is left alone, and the chat line says so rather than replacing gear.

## 5. Enabling it in a league

Beside `Leagues/<name>/modules.json`, list the module by its path under `Modules/`:

```json
{
  "modules": [
    "Core/Game",
    "Core/Player/StartKit",
    "Core/Player/Commands"
  ]
}
```

Nothing is implied: a module a league does not list does not run for its players. A user can add or remove it
without touching the files, in `data/league-modules.json` — `{"Standard": {"add": ["Core/Player/StartKit"]}}` or
`remove`. Either way the Gateway reads the lists once at startup, so a restart is what makes a newly listed
module load. `Core/Game` cannot be removed.

## 6. Rebuilding

```
dotnet build Modules/Core/Player/StartKit/StartKit.csproj
```

The output is `Modules/Core/Player/StartKit/bin/startkit.dll`, which the Gateway hot-reloads when it changes
(and reloads the modules that depend on it with it).

## 7. How it works

`StartKitModule.Load` registers two hooks: `GameEvents.PlayerEntered`, which gives the kit to a character whose
saved flag is not set, and `GameEvents.Command` for `/startkit`. The kit itself:

1. reads the character's class and its attributes from the Gateway's own `SkillCatalog.ClassFor`;
2. plans the slots — the three uniques by name, the rest as bases by id;
3. creates each item through `Game.ModDrop` (the Gateway's own drop builder, which the admin item commands
   use), identifying it and level-capping it;
4. rolls the rares through `ItemRolls` with the pool capped, then checks and if need be re-rolls the result
   until the character can wear it;
5. places each one into its equipment row with `PlayerInventories.PlaceIncoming`, which saves it, and tells the
   client with the same inventory-change record the game sends when an item is equipped;
6. adds the gold to the account's own through `PersonalStashOf`, as `/set_gold` does;
7. recomputes the character's pools so the panel shows the gear's life, defences and speed from the first
   frame.

The module holds no state between runs beyond the per-character flag, and unloads cleanly: both its hooks are
owned by the context's lifetime.
