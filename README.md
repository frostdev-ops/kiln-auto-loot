# Kiln Auto Loot

Automatic looting for Enshrouded, as a [Kiln](https://github.com/frostdev-ops/kiln) mod. Walk through the world and the
mod picks up what lies around you, empties corpses and chests, harvests plants and ripe crops, and breaks barrels and
crates in ruins. Quest items stay where they are, your own storage is never touched, and automatic smashing never
breaks anything inside a base.

The looting runs on the server world: a dedicated server, or your own game while you host. So it works for every
player on a server that runs the mod, single player and co-op alike. The settings window, the toggle key and the short
notes run in each player's game.

## What it does
- **Picks things up around you** (radius 1-50 m, 15 m by default): loose things in the open (rocks, sticks, ore,
  mushrooms, dropped potions and arrows), finds you collect (fossils, urns, gnomes ...), what grows on plants
  (berries, herbs, fibre, reeds), the critters you use as fishing bait (fireflies, moths, grasshoppers, scarabs,
  pillbugs, frogs, maggots; never animals or pets), ripe crops from farm beds, and fish swimming free if you want
  them (see "Fish" below). Each group has its own switch and, if you like, its own radius. Ripe crops have two
  switches: out in the world, and in or near a base, so the fields in your base can stay as decoration.
- **Collects from your farm animals** (off by default, switch **Farm animal produce** on): the milk, wool and other
  produce your grown farm animals have ready, within your main radius, as the game's Collect does (with its pickup
  note). Babies are never grown up and no animal is petted: the mod takes only what waits in the animal. On a
  server, only for players whose user group may access inventories (canAccessInventories), the right the game asks
  for at a chest.
- **Empties containers**: corpses of defeated enemies, bosses, mini bosses and elites included (switch **Bosses and
  mini bosses** or **Elite enemies** off to loot those yourself), chests, coffins, cupboards and heaps out in the
  world, the trash heaps and junk piles of camps and ruins and the old tool racks of mines too (since 0.2.28; heaps
  rigged with a bomb stay for you). A fresh container waits a moment before it is opened (1 s by default), so the game has time to fill in its
  special loot. What it takes out arrives the way the game's own loot-all brings it, with
  the "+N" popup, so mods that react to what you pick up, such as Loot Leveler, see it too. When something stays behind
  (your skip list, a quest item, a bag rule), the rest moves stack by stack, and those stacks arrive that way too
  wherever the server's Kiln can move them like a pickup (new in 0.2.21; see Requirements).
- **Loot corpses only** (new in 0.2.20, **Looting** page): one switch for enemy loot and nothing else. The mod empties
  the corpses of defeated enemies and takes what they drop on the ground (the loot big Shroud enemies throw around
  where they fall, fog nest drones' Archaic Essence orbs), and leaves everything else: nothing else from the ground, no
  plants, crops, critters, fish, farm animals or chests, no smashing. Bosses and mini bosses, and elites, still follow
  their own switches. Your other switches are kept (greyed out while it is on) and count again when you turn it off.
  Thanks to p0nx77 for the idea.
- **Leaves things behind on purpose**: quest items stay in containers for you to take, and a skip list keeps any item
  you name (by name, part of a name, or a whole group) on the ground and in containers. A plant whose harvest would
  bring a skipped item is left alone, and so is a tree that would give one with "Cut down trees" on (a felled tree's
  wood, twigs and resin fly to whoever stands close), unless you pick **Trees with skipped items: Cut down, leave
  skipped items on the ground** (Smashing page): then those trees come down too and what you skip stays where it
  falls. While that is chosen, nothing you skip flies to you when you walk near it, from a tree or from anything else;
  the game's auto-collect loose loot option and the area-loot key leave it too (collection fixed in 0.2.29, following you fixed in 0.2.31). Press E on an item
  to take it yourself. A corpse that keeps a skipped item stays where it fell (the game removes a corpse
  only once it is empty); `kiln/logs/kiln.log` has a `loot:` line for each corpse, chest or creature pile that kept
  something, saying what and why. Old books lying in villages and ruins stay put unless you switch **Old books** on,
  and even then not in or near a base, where they may be part of the décor.
- **Smashes** barrels, crates, pots and wrecked furniture around you, up to four a second, nearest first, never in a
  base. With "Only what I can see" on, only what you can see: a barrel on a stack or a shelf in the room counts, the
  room next door or the cellar below doesn't. Furniture the world placed (barrels, bales and tables of ruins and
  villages, also those players could build too) breaks like any barrel, away from a base; **furniture a player built
  is never smashed**, in a base or out in the world (Kiln tells them apart: the game marks what players build). The
  first time a player's furniture in reach stays, a note says so, once ever. Optional: bee hives, and, experimental,
  trees. ("Also buildable furniture" only counts on a server whose Kiln cannot tell who placed a prop.)
- **Bombs and explosive arrows mine** (new in 0.2.27, **Smashing** page, off until you turn it on): what your bombs and
  explosive arrows blow out of the ground goes into your bag, as your pickaxe would give it (stone, dirt, ore and the
  other ground materials, in the game's own amounts). A full bag leaves the rest on the ground at the blast.
  The game's digging is untouched: the mod only checks the ground before and after it, never stops or repeats it.
  If another dig overlaps, or the ground cannot be checked, that blast gives no extra materials. This avoids counting
  the same ground twice. Hosts can switch it off for everyone (**Mining with blasts allowed**, World page). Thanks to
  Pawz for the idea.
- **Bigger stacks**: every stackable item up to 9999 by default (at most 65535, 0 = the game's own sizes).
- **Pauses** while a game window is open (a chest, crafting, a dialogue, the inventory, the map, the pause menu), and,
  if you switch it on, while an enemy is near.
- **E is yours**: whatever the switches say, anything you press or hold E on is taken as in the game without the mod.
- **Profiles**: switch your whole setup in one go, in the window or with a key (give **Next profile** a key in Kiln's
  Keys page to cycle them; any profile can have its own key). Built in: Everything, Wood & sticks, Stone & ore,
  Plants & crops, Plunder, Treasure hunter; make your own from any setup.
- **Skip list or only list**: leave chosen items behind, or take nothing but the ones you list (exact items, parts of
  names, whole categories). A plant is harvested whole once anything it gives is wanted.
- **Gather focus**: take one item by hand, press **F11**, and only that item is collected around you until you press
  F11 again.
- **Rarity**: weapons, armor, rings and shields below a rarity you choose stay where they are.
- **Only what you can see** (on by default): wherever the game or server can check line of sight, what you can see
  from where you stand decides what is in reach, so a cave's loot stays in the cave and the cave doesn't empty the hill
  above it, while a corpse down a slope in plain view is taken. A closed door hides what is behind it, an open one
  doesn't (where the server's Kiln can read doors; see Requirements).
- **Show corpse sight rays (debug)** (off by default, **Where & bag**): draws the actual corpse sight checks in
  red, with an orange cross at a blocking voxel, in single-player or a world you host. This does not change looting.
- **Height window** (off by default): where line of sight can't be checked, or with "Only what I can see" off, only
  what is within the meters you set above or below you. Critters (fishing bait) are the exception: they hover above
  the ground, so they are taken anywhere within your main radius, above or below you.
- **Salvage** (new in 0.2.0): turn gear into runes, as many as the game's own Trash gives. In F8's Salvage tab, mark
  what can go (marked rows are red) and salvage it in one go, with a confirm that lists the items and the runes. Keep
  protects an item for good. Rules for new gear (off until you add one): weapons, shields, armor, rings or all gear up to
  a rarity and level, a moment after it arrives, each piece once. A rule only **marks** gear (red in the tab), never
  salvages it: you salvage marked gear yourself, in the tab. Automatic salvage comes back once Kiln can prove an item's
  history. Gear of your own you put into a world chest and take out again isn't marked (the server remembers it until it
  restarts). Loose gear you pick up from the ground meets the rules too (where the server's Kiln reports it). Loot
  Leveler's levelled copies don't meet salvage rules yet; a future Kiln/Auto Loot release links them exactly. Gear any
  other mod gives you is left to you as well. Worn gear, the action bar, kept and quest items, gear with a gem and
  everything in chests are never touched. The salvage you start uses Kiln's checked take, which reads the gem slot
  inside the take, so an item with a gem in it is never taken; where the server's Kiln cannot run it, it takes as in
  0.2.20, and a gem put into an item during the step before the game runs the take still goes with it. Give
  "Salvage marked gear" a key in Kiln's Keys page if you like (no key by default).
- **Bag-aware**: top up only the stacks you already carry, keep some bag slots free, or stop at a set amount of an item
  or a whole category ("500 wood logs"). Kept slots are backpack slots (the action bar does not count); plants, crops
  and creature piles are still collected while there is room above them.

## Install and update
Since 0.2.31 Kiln Auto Loot is one file, `kiln-auto-loot-<version>.kiln`. The zip on
[Nexus Mods](https://www.nexusmods.com/enshrouded/mods/355) and in
[Releases](https://github.com/frostdev-ops/kiln-auto-loot/releases) holds just that file.
- **With the Kiln Launcher:** double-click the `.kiln`, drag it (or the zip) onto the launcher, or pick it with
  **Add mods**. On a dedicated server, install it on the server too: the looting runs there.
- **By hand** (a dedicated server, or a game without the launcher): put the `.kiln` into `kiln/mods/`. To update,
  replace the old file with the new one; don't keep two versions side by side.
- **Coming from 0.2.30 or older that you copied in by hand?** Delete its `kiln-auto-loot` folder from `kiln/mods/`. A
  folder with the same id wins over a `.kiln`, so the old version would keep running (Kiln's log and the launcher's
  Mods page say so).
- **Your settings are kept.** They never lived in the mod's folder: your settings and the world's (`kiln-auto-loot-*.json`)
  live in Kiln's active config folder — with a **Kiln Launcher profile**, that is the profile's `config/` folder
  (`%LOCALAPPDATA%\Kiln\profiles\<profile>\config\` on Windows, `~/.local/share/kiln/profiles/<profile>/config/` on Linux,
  or `kiln/profiles/<profile>/config/` in copy mode; also reachable from the launcher's **Configs** tab or in-game
  **Kiln menu > Settings > Kiln Auto Loot**), and only without a launcher profile (manual drop-in install or dedicated
  server) in `<game>/kiln/config/`. Your profiles, the notes you have seen, the counter log and the game data cache live
  in `kiln/data/kiln-auto-loot/` (shared by default, or in the profile's `data/kiln-auto-loot/` when per-profile data is
  on). Updating or removing the mod leaves them alone.
- The launcher's update notice follows the GitHub releases (tag `v<version>`, file `kiln-auto-loot-<version>.zip`);
  a copy installed from the launcher's Nexus Mods catalog is checked there.

## Using it
- **F8** opens the settings window (follows Kiln's UI scale in the game and translucent looks); **F9** turns auto loot
  on and off; **F11** turns the gather focus on and off.
  Next profile has no key until you give it one. All keys can be changed in Kiln's Keys page.
- Every change takes effect at once, except switching the whole mod off and on (that needs the world to start again).
  Window edits save straight away; quick F9 presses are written to disk once shortly after the last press (and when
  the game closes) so rapid toggles do not stall slow disks. On a dedicated server, if the server's reply to your
  settings is missed during a slow join, your game asks again every few seconds until it arrives (stopping after a few
  tries with a line in `kiln.log`).
- Inside Kiln's active config folder (your launcher profile's `config/` folder as above, or `kiln/config/` without a
  launcher profile): your own settings are in `kiln-auto-loot-client.json` (the active Auto Loot profile), the world's
  settings in `kiln-auto-loot-server.json`, and where the Skipped note shows and how big (F8 > Filters) in
  `kiln-auto-loot-popup-client.json` (created on load in the game client, not on a dedicated server; its full path is
  logged as `popup:` in `kiln/logs/kiln.log`). Your saved Auto Loot profiles live in `kiln/data/kiln-auto-loot/profiles.json`
  (or the launcher profile's `data/kiln-auto-loot/profiles.json` when per-profile data is on).
- When you host, the World tab sets the stack size, the backpack cheat and the limits for your players. On a dedicated
  server those come from the server's file, and the server can cap what each player chooses (the window shows it).
- Players who join without the mod get the server's default settings.

## Good to know
- **Salvage** cannot be undone. Each salvaged item gets a line in `kiln/logs/kiln.log`. The runes follow the game's own
  Trash formula; the mod checks it against a Trash by hand and switches salvage off in that world if they differ.
  A player who leaves or crashes in the moment between an item's take and its runes may, on a server, come back with
  both (the character file and the world are saved apart); the item is never lost.
- **Stacks**: if you remove the mod or lower the stack size, the game cuts every stack above its own size back the next
  time it handles it, and the rest is lost. Split big stacks first.
- **Felled trees** may not grow back. Try tree felling in a test world, or back up your save.
- **Trees with skipped items: Cut down** (new in 0.2.25, off by default) changes more than trees: while you have it,
  anything on your skip list (or, with Only or the gather focus, anything you don't take) stays on the ground instead
  of going into your bag when you walk over it, wherever it came from. The game's auto-collect loose loot option
  and the area-loot key leave it too. Since 0.2.31, held loose drops stop following you in a pile (0.2.30's fix did not take hold in every game).
  **While you stay within 7 m of an item held this way, other players' auto-collect and area-loot key leave it too.**
  E and Auto Loot's own collection still work. Walking farther away, leaving, or changing your filter so it takes the
  item ends that hold within a second. On a server, update the server to **0.2.31 and restart it** (hosted: restart the
  game). Where the pull cannot be stopped, 0.2.29's protection stays: skipped items cannot enter your bag through the
  game's auto-collect, but may still follow you. `kiln/logs/kiln.log` says whether the pull can be stopped.
  On a server whose Kiln cannot keep walk-over pickups on the ground, trees with a skipped item stay standing instead
  (`kiln/logs/kiln.log` says which at the start of each world).
- **Fish** (off by default): the mod grabs fish swimming free, the ones you can grab by hand while swimming
  (Shimmerfin and Lakehopper, mostly in the Veilwater Basin's lakes), within your main radius, in sight (or within the
  height window where line of sight can't be checked).
  It cannot take the fish of a fishing spot: those are not in the water until one bites your rod (the game makes the
  fish then, and its item only once you land it), so fishing stays a rod job. Fish you release into a pond stay there.
  With Fish on, `kiln/logs/kiln.log` has a `fish:` line for each fish you pass (taken, or why not) and for each
  fishing spot in reach.
- **Pulling items in**: with "take things where they lie" off, there is no flying-to-you animation (the game draws that
  in the player's own game); things are still picked up.
- **Line of sight** ("only take what I can see") needs Kiln's line-of-sight checks (queries.line_of_sight). Where a
  game or server doesn't have them, or they don't answer yet while a world loads, the height window decides instead,
  and the window says so. For smashing, a check that doesn't answer leaves only that one prop to the height window.
  Smashing uses at most a quarter of the game's line-of-sight checks in any moment (all players together), so other
  mods and creatures keep theirs.

## Requirements
Kiln 0.2.0-dev.32.24 or later (since 0.2.31, the first version shipped as a `.kiln`; 0.2.30 and older needed
0.2.0-dev.31.35), on the server and (for the window, the keys and the notes) in each player's game.
Enshrouded's update of 2026-12-01 (client 27063612, dedicated server 27054986) needs Auto Loot 0.2.19 or later (0.2.18
loads there but misses most loose items) and a Kiln that knows that game build (0.2.0-dev.32.8 or later in the game,
0.2.0-dev.32.4 or later on a dedicated server).

Bombs and explosive arrows mine (0.2.27) works on the server's side and was tried on game server build 27094742
with Kiln 0.2.0-dev.32.16. The blast templates and programs are read from that world's game data by name. Where
the server's Kiln cannot follow the game's blasts, `kiln/logs/kiln.log` says so at the world's start (`blast mining:
off in this world: ...`) and blasts give what the game gives.

Loot Leveler and other mods that react to the game's pickups see the gear Auto Loot moves out of a chest or corpse
(when your skip or only list, a quest item, the rarity rule or a bag rule leaves something there): the server's Kiln
(your own game's when you host) moves those stacks like a pickup. Kiln also lets the salvage rules mark gear picked up
loose from the ground and gives the salvage you start its checked take. Where the server's Kiln cannot do one of these
on its game build, Auto Loot works as before: those stacks still move, just without the game's pickup notice; gear
picked up from the ground is left to you; the salvage you start takes as in 0.2.20. `kiln/logs/kiln.log` says at each
world's start which way each goes (`slot moves: like a pickup` or `plain`, `items received: on` or `off`, `salvage
takes: checked` or `plain`).

Line of sight sees doors: a closed door hides what is behind it. Where the server's Kiln cannot read doors on its game
build, it sees terrain and building blocks only, as in 0.2.21, so a closed door hides nothing. `kiln.log` says at each
world's start which way it goes (`line of sight: sees doors` or `line of sight: voxels only`).

## Building
You need the .NET 10 SDK. Kiln's packages come from Kiln 0.2.0-dev.32.24's public SDK feed, set in `nuget.config`
(`https://frostdev.io/kiln/downloads/0.2.0-dev.32.24/sdk/feed/index.json`); everything else from nuget.org. Run every
command from the repo's root.
```sh
dotnet build                                 # build
dotnet build -c Release -t:KilnPack -p:KilnPackageOutputPath=dist/   # dist/kiln-auto-loot-<version>.kiln and its release zip
dotnet test tests/Offline                    # the offline tests (after the pack they check the .kiln and the zip too)
```
The release zip, `kiln-auto-loot-<version>.zip`, holds only the `.kiln`: the same file goes to Nexus Mods and to the
GitHub release (tag `v<version>`), where the launcher's update notice looks for it by that name.
`tests/LabTest` and `tests/LabSmash` are test mods for a Kiln lab server (`kiln test`).

## Credits
Salvage: ideas by **netjunk** (rules for new pickups, mark and salvage in bulk, the confirm) and **HadToRegister**
(marked items shown in red, the optional "Are you sure?", the Salvage chest still to come).

Farm animal produce: written by **potter420** (pull request #3, after their own request in issue #2).

Inspired by **Auto Loot Plus** by cw (Nexus Mods, Enshrouded mod 170), whose open source showed how automatic looting
can work in Enshrouded and served as our guide for its behaviour.

## Licence
MIT, see `LICENSE`.

## Support

[![Support Kiln and our mods on Ko-fi](https://frostdev.io/kiln/support/ko-fi-banner.png)](https://ko-fi.com/frostdev_ops)

Kiln and our mods are free. If they make your Enshrouded better, you can support us on [Ko-fi](https://ko-fi.com/frostdev_ops).
