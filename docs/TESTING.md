# Testing Kiln Auto Loot in the game

The offline tests (`flock /tmp/kiln-auto-loot-build.lock dotnet test tests/Offline -p:UseSharedCompilation=false`) and the lab test mods (`tests/LabTest`, `tests/LabSmash`) cover the
rules and what a dedicated server can show without a player. Everything below needs a real player in a real world.

## 0.2.31 held drops in a real game: what the counter log says

IamSky009's hosted 0.2.30 session (2026-12-05) showed `pullRuns=3434 pickupHeld=2706 pullStopped=0 pullKept=0
pullAdded=0`: the program ran and the game's collections of skipped logs and stones were refused, but no drop was ever
kept, so they followed him. 0.2.31 also keeps every drop whose collection was refused (no world scan needed) and adds,
after `pullRuns=`: `pullAsked=` (refused drops handed over), `pullLooks=`, `pullSkips=untagged/noStamp/otherPlayer/
taken/saved/ownOverride/noRelease` (looks each gate left to the game) and `pullQueryFails=`; a failed scan is said once
per world in `kiln-auto-loot.log` (`held drops: the search for drops the game pulls failed (...)`). Never saved now also
accepts DoNotSave in the game's own template data when Kiln's template flag is unknown. In a player's log, `pullStopped`
rising with `pickupHeld` means it works; `pullAsked` rising with `pullStopped=0` names the gate in `pullSkips`.
A failed read of a scanned drop also counts in `pullQueryFails`; refused drops are still processed. A refused-drop
read failure does not prevent later hand-offs from being processed and is reported through the existing once-a-minute
error log. The once-per-world scan message is still written if a hand-off or cleanup throws in that same step.
Offline tests only; no game was launched.

## 0.2.30 held-drop fix: verification scope

The release kit uses the full offline suite only; no game or live server was launched for 0.2.30. The baseline had
1,367 tests; this release has 1,373. New review regressions cover a delayed add targeting a reused entity id, cleanup
when the pull scan throws, a warmed allocation-free mod loop, the real query adapter's buffer growth, and an unknown
template with a runtime DoNotSave tag (not enough to qualify).

Static basis: client 27093864 and server 27094742; Kiln 32.17 at `7e64d38d`. The game tags through the player's action
sequence, reads AreaLootOverride before tagging/collecting, and releases AreaLoot when its target lacks the player
components. The mod points that target at the pickup itself, leaving release/physics cleanup to the game. Its host-only
system program queues AreaLootOverride at the end of the step and rechecks SpawnTime immediately before each add,
including retries after a full buffer. Tick-thread reads/stores and worker command-buffer writes follow Kiln's APIs.

The persistence guard uses **Spawn.Template(...).NeverSaved == true**, Kiln's documented template DoNotSave guarantee,
not merely a runtime tag. Unknown metadata fails closed. Existing overrides are not claimed. Overrides are cleared to
zero (not structurally removed) when released or unloaded; their inert component remains until the drop disappears.
The mod's ownership bookkeeping is not saved. A process crash cannot save these never-saved pickups. A hot reload clears
active overrides; drops carrying an inert override from before the reload are conservatively left to 0.2.29 behaviour.

The scan runs only while someone has the choice in effect; existing holds are checked once a second even with nobody
holding. It uses one complete query walk, at most one buffer-growth retry, and reusable result buffers; work and memory
scale with live tagged/held drops, with no fixed drop limit. The warmed fake-world mod-loop test checks zero managed
allocations. It does **not** measure native query allocations or real-server timing; new holds and buffer growth allocate.

Missing reads, a layout mismatch or an unreserved program leave 0.2.29's collection refusal intact and log the reason.
Install the complete `.kiln` (it carries `kiln.programs.json`), then **restart the dedicated server or hosted game's process**:
Kiln reserves declarations before its scheduler starts. Reloading code alone cannot add a new declaration. Hosted and
dedicated worlds use the same server-only path; joined clients do not add components.

**Still unverified in a game:** hosted/dedicated visual settling, E pickup, Auto Loot taking an excluded drop, save/restart,
unload/reload and real-server cost. In shared worlds the override belongs to the item: while its skipping player stays
within 7 m, other players' auto-collect and area-loot key leave it too; E and Auto Loot still work. The hold is rechecked
once a second (including when the player leaves or moves beyond 7 m). No player-run test was requested or performed.

## 0.2.29 walk-over fix: verification scope

The review and release kit use offline tests only; no game or lab server was launched for 0.2.29.
The regression tests cover the real `OnLoot` handler's cancellation, E and injected-loot exclusions, other players,
turning the choice off, and the shared one-minute `pickup:` log limit. They also cover pickup/template item ids,
container and harvest targets, missing items, and avoiding per-refusal closures and reads for unaffected players.
The fake game allocation check does not measure Kiln's own small `World.ReadBytes` pickup buffer.

Static reference: Kiln 32.16 (`780a6262`), `native/services/gameplay/intercept.cpp`: a canceled loot request is
rewritten to `DeclinedInteraction` before the game handles it, so the loot request cannot move an item. This does
not itself clear `AreaLoot{player}` or undo the game's pull animation. The earlier game analysis says the drop is
asked for again each step and falls back out of range; that visual/tag cleanup has not been checked in a real game
for this release. A skipped drop may still be pulled toward the player while they stay close. E pickup and tag
cleanup after walking away remain in-game risks, not offline-proven results. Both hosted and dedicated worlds use
this same server handler.

`pickupHeld` counts refused attempts, not unique items: area loot can raise it every server step. The mod's
`pickup:` line is shared across all items and limited to one per minute. Kiln's own `loot declined` messages are
Debug-level and can be per attempt when Debug/Trace logging is enabled; the normal Info level excludes them.

## Setup
1. Back up your save (stack sizes and felled trees change it).
2. `flock /tmp/kiln-auto-loot-build.lock dotnet build -c Release -t:KilnPack -p:UseSharedCompilation=false -p:KilnPackageOutputPath=dist/`, then add `dist/kiln-auto-loot-<version>.kiln`
   (or the release zip beside it) in the Kiln Launcher and switch it on in your profile (Kiln 0.2.0-dev.32.24 or
   later). A `kiln-auto-loot` folder in `kiln/mods/` wins over the `.kiln`: move it aside first.
3. Set `"counterLog": true` in `kiln-auto-loot-server.json` (it is not in the F8 window): in the Kiln Launcher, Kiln
   Auto Loot > Configs > kiln-auto-loot-server, or by hand in your profile's config folder (`kiln/config/` without a
   profile). The mod then writes its counters every 5 s to `kiln/data/kiln-auto-loot/kiln-auto-loot.log`, from the
   moment Kiln picks the change up (also while the game runs), and its whole classification (the classification dump,
   same folder) when a world starts with it on.
4. Host a world (a test world, or a copy) and walk somewhere with loot: a ruin with barrels, a camp, bushes, a farm.

## 1. Window and keys
- [ ] F8 opens "Kiln Auto Loot <version>" with eight tabs (Salvage is new); switching tabs keeps the width; F8, Esc, the X and Close all
      close it; Esc does not also open the pause menu; while it is open the camera and movement don't react.
- [ ] The status line says whether auto loot is on and names the F9 key; F9 flips it with a short note, also with the
      window open. Rebinding F8/F9 in Kiln's Keys page works and the texts name the new key.
- [ ] Every setting has a tooltip; changes save at once (`kiln-auto-loot-client.json`); editing that file by hand
      updates the open window.
- [ ] With the game in German: the window, the notes and the item names are German and nothing is cut off.
- [ ] The Filters tab right after loading: the item list fills by itself (no "still loading" that stays).
- [ ] Start-up: in `kiln/logs/kiln.log`, `mod kiln-auto-loot <version> loaded in` takes well under a second, and the
      `game data:` line comes a moment later. After a Kiln or game update it says `read from the game ... on a worker`,
      followed by `cache ... written on a worker`; on later starts it says `cache`.

## 2. Loose things
- [ ] Rocks, sticks, ore, mushrooms and dropped items within the radius are picked up without pressing E; each thing
      once (no doubled amounts on stones, mushrooms, fireflies, frogs).
- [ ] Each group switch (ground loot, stones, collectibles, plants, critters, crops in the world, crops in a base, farm
      animal produce, fish) stops its group at once; pressing or holding E still takes a switched-off thing, also
      beyond its group radius and with auto loot off (F9); the radius slider and a group radius larger than the general
      one both work.
- [ ] Old books the world placed (village and ruin furniture that gives Old Books) stay where they are with "Old
      books" off (the default). With it on they are picked up away from any base but stay while you stand in or near
      one, also with a base built around them. E takes them either way.
- [ ] "Take things where they lie" off: things are still picked up (no fly-in), mushrooms and fireflies only right
      next to you.
- [ ] Inventory full: the "inventory full" note appears (at most once a minute) and nothing stutters while loot lies
      around.
- [ ] 0.2.18, the updated game (client 27063612 or server 27054986, Kiln 0.2.0-dev.32.8): the Kiln Launcher shows the
      mod as loaded, not failed. kiln.log has `ground pickups: DynamicRuntimePickupItem (8 bytes: itemId +0, pickupAmount
      +6, rarity +5; item id 0 = its template's item)` once a world starts (`PickupItem (28 bytes ...)` on an older
      game). Rocks and sticks the world placed, things a broken barrel or a felled tree drops, and items you drop are
      picked up; with an only list (`=Twigs`) or the F11 gather focus on sticks, sticks the world placed are taken and
      nothing else. `/autoloot near` lists them with `lists P...`.
- [ ] 0.2.19, the updated game: kiln.log's `game data:` line at the first start says `read from the game` (not
      `cache`) and far more `templates taken` than 0.2.18's 950 (1273 on the game before the update). Chop a tree and
      smash a boulder by hand: every log and stone that lands within the radius is taken, none waits until you walk
      over it (`/autoloot near` names no `LootPickup_Gravity_...` as `not in the template table`). A free-swimming fish
      and a collection piece (a Cyclops skeleton bone) are taken. On an older game build the count is as before.

## 3. Containers
- [ ] A fresh corpse waits about a second, then empties; elites and bosses bring their bonus loot (jewels, runes).
- [ ] The piles creatures leave are taken: skeleton hound and skeleton bones (also in a Hollow Halls), bat fur,
      critter parts.
- [ ] "Bosses and mini bosses" off: boss and mini boss corpses stay for you (try a Fogger Berserker or Heavy Mage
      corpse too). 0.2.26: elite corpses (an armoured scavenger elite) follow "Elite enemies" instead: off, they stay;
      on, they empty also with "Bosses and mini bosses" off.
- [ ] World chests, coffins, cupboards and heaps empty; your own chests and locked chests are never touched.
- [ ] 0.2.28 (IamSky009): a trash heap in a scavenger or Vukah camp, a junk pile in ruins and a rack of old tools in a
      mine are searched and emptied from a distance; with one of their items on the skip list, that item stays in the
      heap and the rest arrives. A heap rigged with a bomb (scavenger camps) is left alone and nothing blows up.
      Standing next to one, `/autoloot near` says `chest` for it in kiln.log (the bomb heap: `not in the mod's table`).
- [ ] Quest items (map pieces, lore scrolls, instruments, eternal ammunition, the farmer hat) stay in containers while
      "leave quest items" is on, and come along when it is off.
- [ ] While a chest, crafting station, dialogue, the inventory, the map or the pause menu is open, nothing is taken
      and the open window never closes or switches by itself; with a controller too.
- [ ] "Pause near enemies": nothing is taken while an enemy is close, it carries on about 2 s after the last one.
- [ ] 0.2.20, "Loot corpses only" (Looting page, under Auto loot): on, corpses empty (also with "Enemy corpses" off)
      and nothing else is taken: sticks, stones, mushrooms, berries, critters, crops, chests and barrels stay, nothing
      is smashed. The switches it decides are greyed out under a note and keep their ticks; a click on one changes
      nothing. A big Shroud enemy (a heavy, berserker, heavy mage or monstrosity, or a critter queen) throws loot on
      the ground: it is taken with "Bosses and mini bosses" on (an elite's: "Elite enemies") and stays with it off;
      fog nest drones' Archaic Essence orbs
      are taken. A log you
      chop by hand away from any fight stays. Off again: everything is taken as before, every switch as it was.
- [ ] 0.2.21, moves like a pickup (Kiln 0.2.0-dev.32.11 or newer, with Loot Leveler): kiln.log at the world's start
      says `slot moves: like a pickup (items.move.pickup)`. Put an item on the skip list that a world chest or corpse
      holds next to some gear, so it stays and the rest moves stack by stack: the skipped item stays; the gear and
      every other stack that moves show the game's "+N" popup; Loot Leveler raises the gear to your level as it does
      after the game's own loot-all. With a Salvage rule that takes that gear: the piece Loot Leveler replaced logs
      `left before it settled`, and its levelled copy is never marked, also when its rarity changed (Loot Leveler's
      levelled copies don't meet salvage rules yet; a future Kiln/Auto Loot release links them exactly); with Loot
      Leveler off, one `salvage: rule ...` line per piece (`(auto loot)`). Gather focus still works: take one item by
      hand, F11, only that item is collected. On Kiln 0.2.0-dev.32.10: `slot moves: plain (...)`, no popup for those
      stacks, everything else as in 0.2.20.

## 4. Plants and crops
- [ ] Berry bushes, herbs, fibre and reeds are harvested, each once per visit.
- [ ] Critters (fishing bait): fireflies at night, frogs in the wetlands, maggots, moths, grasshoppers, scarabs and
      pillbugs are picked up as you walk past (no need to stand still), with "Plants" off too; "Critters" off leaves
      them. Animals and pets around you are never touched. kiln.log has one "critter:" line per swarm: "loot sent", or
      why it was left; a "still there ... did not hand the bait over" line means the game refused the take.
- [ ] "Ripe crops in a base" off: ripe beds in your base stay while you stand in or near it; ripe crops out in the
      world are still harvested. "Ripe crops in the world" off and "in a base" on: the other way round.
- [ ] 0.2.6: "Ripe crops in a base" off also leaves planted algae, wheat and pumpkins in your base (they grow into the
      world's own plants); the same plants out in the world still follow "Plants and bushes" (pumpkins: ground loot).
- [ ] Settings from 0.2.2 carry over: with "Ripe crops" off before, both crop switches are off after the update; with
      "Plants" off before, "Critters" is off too (kiln.log: "carried over from the setting it replaces").
- [ ] Farm beds: only ripe crops; a bed in an early stage (Nettle, Rooibos, sugar cane, plant fibre at stage 1) is left
      to grow.

## 5. Skip list
- [ ] Type 3 letters: suggestions in the window's language; Enter takes the first; a group can be skipped whole and
      taken again; entries show their x; "Clear the list" asks once more ("Keep it" in its place, "Really clear all
      N?" beside it) and then clears; Undo brings the list back, also after closing and opening the window; an unknown
      "=Name" is marked.
- [ ] A skipped item stays on the ground and in chests and corpses, with a short note (at most 3 times per item); a
      bush that would give a skipped item is not harvested; pressing or holding E on it takes it.

## 6. Smashing
- [ ] Barrels, crates, pots and broken furniture in ruins break, up to four a second, nearest first, and their loot is
      picked up. 0.2.12: in a ruin with a room next door or a cellar below full of props, those in view still break
      within a few seconds; so do barrels on a stack or a shelf; nothing behind a wall or under the floor breaks. With
      two players each in a ruin like that, both get smashing.
- [ ] Inside your base nothing breaks; near your base buildable furniture stays whole.
- [ ] 0.2.17, who placed it: kiln.log says `smash: who placed a prop is read (kiln.build)` when the world starts. In a
      ruin or village with "Also buildable furniture" OFF, a stack mixing barrels and bales breaks whole (HadToRegister's
      stack: before, one or two broke and the rest stayed). Also with an older save.
- [ ] 0.2.17: build a barrel or a table with the hammer, remove that Flame Altar (or walk well away from your base with
      the piece still in reach, outside its build zone): the piece stays, with "Also buildable furniture" on and off. With
      the counter log on, `kiln-auto-loot.log` has `left <template>: a player built it: never smashed`.
- [ ] 0.2.17 notice: the first time that happens, a note "Furniture a player built stays." shows for about 8 s; it does
      not come again, also not after restarting the game (`seen-notices.json` in `kiln/data/kiln-auto-loot/`; delete it
      to see the note again). Joining a server with 0.2.16 shows nothing; a 0.2.16 game on a 0.2.17 server shows nothing
      and logs no error.
- [ ] "Fell trees" on (test world!): trees, stumps and logs come down and drop wood; harvest trees (hazelnut, coffee)
      stay. "Smash bee hives": hives break, honey is picked up.
- [ ] "Stones" off: rock boulders stay whole.
- [ ] F9 (auto loot off) with "Smash things around me" still on: nothing breaks around you (0.1.7 kept smashing);
      F9 again: smashing comes back.
- [ ] Chandeliers, telescopes, showcases, doors, ladders and anything of a quest stay whole.
- [ ] 0.2.27 (observe-only; off by default) "Bombs and explosive arrows mine" (Smashing page, off by default). kiln.log at the world's start:
      `blast mining: observing 5 blast programs and 2 explosions; vanilla digs are untouched`. Turn it on,
      throw a bomb at a dirt slope: the crater looks the same as with the switch off, and Grassland Dirt arrives with
      the "+N" popup, about one per two cells removed (stone: one per five). An explosive arrow into stone: Stone
      arrives. With the counter log on, `kiln-auto-loot.log` has `blast: player <id> Terraform_Explosion_TNT_T1 at ...
      removed m1=<cells>; gave <n>x<item>` per blast, and the counter line `blast=<taken>/<dug>/...`.
- [ ] Switch off: a bomb digs as before and gives nothing. World page "Mining with blasts allowed" off (host): nobody's
      blasts give anything, whatever they chose. A second player without the switch: their bombs give them nothing.
- [ ] Full bag: the blast still digs; what does not fit drops at the blast. `blastItems=<given>/<short>` counts bag items and items that could neither fit nor drop.
- [ ] On a server whose user group may not edit the world or a base: a bomb there digs exactly what it dug with the
      switch off (nothing where the game refuses it) and gives only what it removed.

## 7. World tab (hosting)
- [ ] In the main menu, before loading a save: F8, World tab says no world is running and its fields can be changed
      (0.1.6 left them read-only, "Set by the server you play on."); change the stack size there, then load a save:
      `world up ... maxStack=<the new value>` in kiln.log and the World tab shows it in the world.
- [ ] In the main menu: switch a Looting switch in F8, quit the game from the main menu, start it again: the switch kept
      its new value. The skip list's item picker lists items in the main menu.
- [ ] Stack size 9999 (default): wood and stone stack to 9999; 0 brings back the game's sizes; the number field and the
      -/+ buttons work.
- [ ] Backpack cheat on: every backpack recipe gives the best backpack for 1 of each ingredient; off restores them.
- [ ] Lowering "furthest radius" to 20 shows that the server caps your 40 m radius.
- [ ] "enabled" off, back to the menu, host again: the mod does nothing in that world; on again, it is back.

## 8. Profiles, lists, focus and the bag
- [ ] Next profile has no key at first (F10 does nothing here, so another loader's F10 window opens; the profile
      combo's tooltip says to set one on Kiln's Keys page); once given one there, it cycles the profiles with a short
      note; the profile bar shows the active one; New, Rename (with a key such as Ctrl+1, which then switches to it),
      Delete (asks twice) and Reset on a built-in work.
- [ ] "Wood & sticks" takes only logs and sticks (twig bushes are harvested whole, their fibre comes along); "Stone &
      ore" only stone, flint and ore; "Plunder" only corpses and chests; "Treasure hunter" leaves gear below Rare.
- [ ] Only list: "Only this" on an item switches to it; the skip list is kept and comes back when you switch to skip.
- [ ] Gather focus: take a stick by hand, press F11: "Gathering only: ..."; only sticks are collected; F11 again ends
      it; F11 before taking anything by hand shows the hint.
- [ ] Line of sight (Only what I can see, on by default): standing on a hill above a cave, nothing in the cave is taken
      or smashed; inside the cave, nothing on the surface above; a corpse down a slope in plain view is taken.
- [ ] Doors (Kiln 0.2.0-dev.32.12 or newer): a chest and barrels in a room behind a closed door stay; open the door
      and they are looted and smashed. `kiln.log` says `line of sight: sees doors`.
- [ ] Height (the fallback: switch Only what I can see off, set Depth below me 4): nothing more than 4 m below is taken
      or smashed. 0 = no limit.
- [ ] Fill carried stacks: with 30 of 50 sticks in your bag, a pickup of 15 is taken, one of 25 stays; from a chest of
      40 sticks, 20 move and 20 stay.
- [ ] Keep 2 free slots: when only 2 are left, only stacks you carry are topped up. 0.2.13: with more free, bushes,
      reeds, crops, bones and bat fur piles and corpses are still collected until 2 backpack slots are left (empty
      action-bar slots do not count as free); with only 2 left, a crop is harvested into a carried stack only while that
      stack has room for the most the crop gives (corn: 19 of 20 corncobs carried, the crop stays).
- [ ] Fill carried stacks with mushrooms only on the action bar and a full backpack: mushrooms on the ground are still
      picked up into the action-bar stack.
- [ ] Carry limit "=<logs>:100" (from the editor): the mod stops at 100 logs.
- [ ] A broken `profiles.json` (edit it badly by hand) does not stop the game; it is kept as `profiles.json.bad`.

## 9. Optional: a dedicated server
- [ ] Join a server with the mod: your settings apply there, the World tab is read-only with the server's values, a
      skip list with English or German names works, opening a chest pauses only you.
- [ ] A player without the mod gets the server's defaults.

## 10. Salvage (0.2.0)
Use a test world or a copy: salvaged gear is gone. Grep `kiln/logs/kiln.log` for `salvage`.
- [ ] World start: `salvage: yield data seed 8, creep 0.15, trash 5..20, factors 1/0.75/0.5, rune item <id>`.
- [ ] **Calibration first:** trash one upgradeable piece of gear by hand (the game's item menu). kiln.log:
      `salvage check: <name> trashed by hand gave N runes, the formula said N: match`. Try a few: a common level-1
      weapon, an epic armour piece, a ring, one with an upgrade unlocked. Any `MISMATCH` line: salvage turns itself off
      in that world (the tab says so); send the line.
- [ ] F8, Salvage tab: the backpack's gear is listed with rarity, level and runes; worn gear and the action bar are not
      listed; gear with a gem shows "has a gem" and has no Mark button.
- [ ] Mark two items: their rows turn red and go to the top; "Salvage marked (2, N runes)" appears; Unmark works;
      "Clear marks" clears all.
- [ ] Keep an item: it shows "kept", has no Mark button, and a rule never touches it. Click Kept again to free it.
- [ ] "Salvage marked": the confirm lists the items and the runes, "No" sits where the button was and cancels; "Yes":
      the items are gone, the runes are in the backpack (with the game's "+N" note), the tab says
      "Salvaged 2: +N runes", and kiln.log has one `salvage: player ... salvaged <name> ... -> N runes` line per item.
- [ ] Switch "Ask before salvaging" off: the button salvages at once. Switch it back on.
- [ ] Full backpack with no room for runes: nothing is taken ("no room for the runes").
- [ ] Rules: add "Weapons up to Uncommon": kill an enemy or open a world chest that drops a common weapon: it is
      marked (red) in the tab; kiln.log `salvage: rule marks ...`. Gear moved in from your own chest, a crafted weapon
      and what you already carried stay unmarked. The Salvage tab has no "What a rule does" choice, and kiln.log at the
      world's start says `salvage rules: mark only`. Set `"salvageRuleAction": "Salvage"` in your settings file (or keep
      a 0.2.20 one): a weapon out of a corpse or world chest and a loose weapon picked up from the ground (Kiln
      0.2.0-dev.32.11 or newer) are still only marked (`rule marks ...; automatic salvage is off ...`), never salvaged;
      salvage them yourself from the tab.
- [ ] 0.2.21, exact identity: with a rule on, empty a corpse with E, let Auto Loot empty one, and take a weapon out of
      a world chest's screen: each new piece gets one `rule marks` line (`(looted)`, `(auto loot)`, `(opened)`). Not
      marked: a sword of your own you drop into the slot a looted one just left, one you take out of your own chest
      right after looting, and gear that settles after the World tab switched "Salvage allowed" off.
- [ ] 0.2.21, own gear through world loot: with a rule that takes all gear, put a sword you carried (or one you just
      crafted) into a world chest next to an unlooted one, then let Auto Loot empty that chest, and once more take it
      out by hand from the chest's screen: the sword is never marked (`was carried before; the rules leave it`, or
      `following it except 1 carried before`), while the chest's own loot is. Loot a weapon and, before it is marked
      (within a second), put it into a world chest and leave the server; join again and take it out: not marked.
- [ ] 0.2.21, chest gear over a restart: with `"salvageRuleAction": "Salvage"` in your settings file, put a sword
      you carried into a world chest, then restart the dedicated server (hosted: quit to the menu and load the world again) and let Auto
      Loot empty the chest, or take it out by hand: it may be marked now (the server forgot it was yours), but it is
      never salvaged. Then a second player joins carrying a weapon and puts it into a world chest at once; you take it
      out: marked at most, never salvaged.
- [ ] 0.2.21, two players: A opens a world chest's screen, B takes a weapon out of it and puts it back, A takes it:
      not marked. A takes a weapon out, puts it back at once and takes it again: marked at most once.
- [ ] 0.2.21, items received (Kiln 0.2.0-dev.32.11 or newer; kiln.log at the world's start: `items received: on
      (items.received)`): with a rule on, pick up a loose weapon from the ground: one `rule marks ... (pickup)` line.
      Gear out of your own grave after a death, or out of another player's grave, is never marked or salvaged, with
      either action. Loot Leveler's levelled copies don't
      meet salvage rules yet (a future Kiln/Auto Loot release links them exactly): never marked. Gear another mod gives
      you (its give command) and gear out of your own chest stay unmarked. A marked weapon you put into a world chest and
      let Auto Loot take out again gets no second `rule` line. On Kiln 0.2.0-dev.32.10: `items received: off (Kiln
      0.2.0-dev.32.11 or newer has the event)`, and ground pickups stay unmarked.
- [ ] 0.2.21, the checked take (Kiln 0.2.0-dev.32.11 or newer): kiln.log at the world's start says `salvage takes:
      checked (Items.TakeChecked)`. Mark ten weapons, one of them with an empty gem slot, salvage them, and while it
      runs socket a gem into that one at a Shroud Forge before its turn: the forge works as always, that weapon stays
      in your backpack with its gem (`the take of <name> was refused (GemSocketed)`, or `changed ... (Gem)` when the
      gem landed before the last check), and the rest are salvaged. On Kiln 0.2.0-dev.32.10: `salvage takes: plain
      (Kiln 0.2.0-dev.32.11 or newer has them)`, and the Salvage tab's own salvage works as in 0.2.20.
- [ ] 0.2.21, salvage stops: mark ten pieces, salvage them, and switch "Salvage allowed" off in the World tab while
      it runs: the pieces not yet salvaged stay (`salvage stopped before its take: nothing was taken`), the tab says
      the server switched it off, and runes already owed still arrive. Then, with salvage on, confirm a salvage and hit
      Keep on one of the items at once: if Keep lands before its turn, that item stays (`changed while its runes were
      checked (Kept)`); if it lands while that very item is being taken, Keep is refused, the row says "being salvaged
      - try again in a moment" (`while being salvaged; refused`) and the item goes, never shown as kept.
- [ ] Key: give "Salvage marked gear" a key in Kiln's Keys page (no default): it opens the confirm.
- [ ] Save and quit right after a salvage, load again: no item back, no runes twice; kiln.log shows no "open salvage"
      or says how they were settled.
- [ ] World tab, "Salvage allowed" off: the tab says the server switched it off.
- [ ] Joined (dedicated server with 0.2.0): the same list and buttons work; a server on 0.1.x: the tab says the server
      does not run this version.

### For netjunk and HadToRegister (test build)
1. Back up your save. Import the zip in the Kiln Launcher (needs Kiln 0.2.0-dev.29.18 or later on both sides).
2. Trash one piece of gear by hand first, then send the `salvage check` line from `kiln/logs/kiln.log`.
3. F8 > Salvage: mark a few pieces, salvage them, check the runes. Try a rule for new pickups (Mark first).
4. Not in this build: red slots in the game's own inventory, a Salvage button in the chest screen, the Salvage chest
   (they need Kiln changes or come next); the tab's list stands in for them.

## What to send back
`kiln/logs/kiln.log`, `kiln/data/kiln-auto-loot/kiln-auto-loot.log` and the classification dump, plus a note of which
boxes failed.
