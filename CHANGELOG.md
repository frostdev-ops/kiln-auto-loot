# Changelog

## 0.2.38
- **Plants and other single-harvest nodes should no longer give their yield twice when you press E at the same time.**
  When Auto Loot harvests a plant, ripe crop, fog-nest crystal, creature drop pile, bait swarm or dual-component pickup
  at the same moment you press E (or another player's Auto Loot reaches it), the second take is held back so the node
  gives its yield once, while still allowing a retry if the first take rolled back with a full bag.
- **Harvest nodes tried while your bag is full should now retry once you free room, and say why they stayed.** Before,
  a fog-nest Archaic Essence node, wild plant, ripe crop or creature pile whose first harvest failed because your bag
  was full stayed marked "already harvested" until you walked away long enough to reset the visit, with no notice or
  log line. Auto Loot now notices when `DestroyOnLoot` did not fire, shows the inventory-full notice, logs the reason
  (and reports it in `/autoloot near`), and retries once room opens (or periodically without spamming).
- **Player-planted refilling fruit, nut and coffee trees should now be harvested automatically.** Grown player-planted
  hazelnut, date palm, banana, coconut palm and coffee trees refill their own inventory over time; Auto Loot now reads
  and collects their ready produce on the same schedule as farm animals, following "Ripe crops in a base" in bases,
  "Plants" elsewhere, your skip/only/bag rules, and server inventory-access permissions.
- The minimum Kiln is still **0.2.0-dev.32.24**. To update, replace the `.kiln` file with the new one.

## 0.2.37
- **F8 follows Kiln's UI scale.** In the game and translucent looks, the settings window now follows
  “Match the game's UI scale”. The controls keep their compact size at 100%. The Skipped note still uses
  its own size setting. Thanks to PhxAs5as5in for reporting the small text on 4K displays.
- **No longer stuck waiting for the server's settings reply on a slow join.** Before, if the server's first reply to
  your settings was lost while joining, F8 stayed on "No answer from the server yet" until you changed a setting or
  toggled F9 twice. Your game now asks again every 3 seconds until the reply arrives, stopping after 10 attempts with a
  warning in `kiln.log`.
- **F9 no longer writes the settings file on every press.** Toggling auto loot still takes effect and notifies the
  server right away, while quick presses are written to `kiln-auto-loot-client.json` once after a short pause (and when
  the game closes) so slow disks do not hitch.
- The minimum Kiln is still **0.2.0-dev.32.24**. To update, replace the `.kiln` file with the new one.

## 0.2.36
- **The "Delete?" and "Clear all?" confirm buttons are easier to read.** Their orange and red text could hardly be read
  on a hovered or pressed button, and on the resting button in Kiln's ember look. They use the look's own button text
  now.
- **A full bag no longer stops a corpse or chest at its first item** (reported by HTR). With the backpack full, a
  corpse holding Bones (which had no room) and then Raw Fatty Meat (which would top up the meat you carry) gave
  nothing: the game's loot-all stops at the first item without room. Now, while your bag has fewer free slots than the
  corpse or chest has items, Auto Loot goes item by item: what has no room (or is past a carry limit) stays, and the
  rest still tops up the stacks you carry. `kiln/logs/kiln.log` names what stayed and why, as before ("no room in
  your bag" when no bag rule is on).
- **Salvage goes on past an item whose runes have no room.** Before, the first such item ended the whole request; now
  only that item stays and the rest are still salvaged when their runes fit.
- **Servers that set your settings (Kiln 0.2.0-dev.32.37's "Locked for players").** While you are on a server that
  sets some of Auto Loot's settings for everyone, the F8 window shows them greyed out with "Set by the server" and the
  server's value; your own choices stay saved and are back when you leave. Your profiles only ever keep your own
  settings (the server's never reach `profiles.json`), and switching to a profile that would change a setting the server
  sets waits until you leave, with a note saying which. F9 on a server that sets auto loot on or off says so instead of
  failing, and the Skipped note's place and the debug sight rays show "Set by the server" too when the server sets them. Works with any Kiln (older ones only set `[Synced]` settings).
- The minimum Kiln is still **0.2.0-dev.32.24**. To update, replace the `.kiln` file with the new one.

## 0.2.35
- **New opt-in setting: "Still loot skipped items inside a Flame Altar"** (F8 > Filters, off by default; suggested by
  HTR). Items on your skip list stay left behind out in the wild while still being auto-looted normally inside active
  Flame Altar bases across plants, crops, loose pickups, chests, corpses, and felled trees. Only mode, F11 gather
  focus, minimum gear rarity, quest items, group switches, and bag rules still apply as usual.
- The minimum Kiln is still **0.2.0-dev.32.24**. To update, replace the `.kiln` file with the new one.

## 0.2.34
- **Smoother server performance (fewer tick spikes and GC pauses).** Spreads heavy ruin-smash work across server ticks,
  paces idle LootLoop scans, and eliminates background allocations on idle and paused ticks so hosted and dedicated
  servers stay responsive.
- **The Skipped note's Size slider works directly in percent (50-200 %).** Typing a number with Ctrl+Click or Tab, or
  stepping fast with a key or controller, now uses real percents instead of five-percent steps that multiplied your
  number by five. Hand-edited sizes that are not a multiple of five stay intact when you move the note's position, the
  slider grab greys out while at Kiln's own place, and the slider label updates on the same frame as you move it.
- **Closing the F8 window with X keeps discarded popup edits discarded.** Uncommitted slider or drag changes dropped
  when closing via the title-bar X are no longer saved if you reopen F8 or leave the game later.
- **Startup log and docs for `kiln-auto-loot-popup-client.json`.** When the game client loads, `kiln/logs/kiln.log`
  logs the full path of `kiln-auto-loot-popup-client.json` (`popup: ...`, inside your active Kiln Launcher profile's
  `config/` folder, or `<game>/kiln/config/` without a profile), and the README now reflects launcher profile folders.
- The minimum Kiln is still **0.2.0-dev.32.24**. To update, replace the `.kiln` file with the new one.

## 0.2.33
- **The skipped-item notes are their old size again** (reported by HTR). Since 0.2.31 the "Skipped" note that Auto Loot
  draws in the corner you picked had grown (its text, box and gaps came out up to almost twice as big, depending on your
  screen). It is the size it was in 0.2.30 now. The size you set under F8 > Filters > "Skipped note: place and size"
  still applies on top of that, and the note at Kiln's own place is Kiln's note, as before.
- Nothing else changed. The minimum Kiln is still **0.2.0-dev.32.24**. To update, replace the `.kiln` file with the new
  one, as for 0.2.31.

## 0.2.32
- **The settings window is its old size again** (reported by HTR and Wulfhram). In 0.2.31 the F8 window had grown to
  about twice its size and almost went off the screen. It looks and fits as it did in 0.2.30 now: same layout, same
  text size, nothing moved or removed.
- Nothing else changed. The minimum Kiln is still **0.2.0-dev.32.24**. To update, replace the `.kiln` file with the new
  one, as for 0.2.31.

## 0.2.31
- **Worlds load faster with bigger stacks on** (found in HTR's logs). Auto Loot gave each item its bigger stack size
  one at a time as the world loaded. On some PCs that held the world for about 20 seconds, and again after a mod
  reload. Now every item gets it in one go. The same items get the same stack sizes, and `kiln/logs/kiln.log` says how
  long it took.
- **Skipped logs and stones really stop following you now** (reported by IamSky009). 0.2.30's fix never took hold in
  his game: the skipped drops stayed out of his bag but were still pulled after him in a pile. Now each skipped drop
  the game tries to put in your bag is also kept where it is from then on, so at worst it stops at your feet the first
  time and stays there when you walk on. A drop that cannot be read no longer stops other refused drops being kept
  in place. E still takes it.
- **The counter log says more about held drops.** With `"counterLog": true`, the `pull...` fields now also show how
  many drops were looked at and why any were left to the game, and `kiln-auto-loot.log` says once per world if the
  search for pulled drops fails, even if a drop cannot be read in the same step. This only affects **Trees with
  skipped items: Cut down**.
- **Kiln Auto Loot is now one file, `kiln-auto-loot-0.2.31.kiln`.** Double-click it, drag it onto the Kiln launcher,
  or pick it with **Add mods**; the zip on Nexus Mods and GitHub holds just that file, and the launcher takes the zip
  too. Without the launcher (a dedicated server, for example), put the `.kiln` into `kiln/mods/`. If you copied an older
  Auto Loot in by hand, delete its `kiln-auto-loot` folder from `kiln/mods/`, or the old folder is used instead of the
  new file. To update later, replace the file: don't keep two versions side by side.
- **Your settings, profiles and logs are kept.** They already lived outside the mod, in `kiln/config/` and
  `kiln/data/kiln-auto-loot/`, so nothing moves.
- **Needs Kiln 0.2.0-dev.32.24 or newer** (it was 0.2.0-dev.31.35), on the server and in each player's game that has
  the mod. **Update the server to 0.2.31 and restart it** (hosted: restart the game).

## 0.2.30
- **Skipped drops stop following you in a pile.** With **Trees with skipped items: Cut down, leave skipped items on
  the ground** chosen, the loose drops it holds stay where they fall instead of being pulled after you. The skip
  list, only list and gather focus all count, and this applies wherever the loose items came from, not only trees.
- **Shared drops:** while you stay within 7 m of an item held this way, **other players' auto-collect and area-loot
  key leave it too**. E and Auto Loot's own collection still work. Walking farther away, leaving, switching the
  choice off, or changing your filter to take the item ends that hold within a second.
- Only loose drops the game never saves are kept in place; drops with their own special collection rules are left
  alone. If the server cannot stop the pull, 0.2.29's protection still keeps skipped items out of your bag, but they
  may follow you. `kiln/logs/kiln.log` says which works when the world starts.
- The choice stays off by default. **Update the server to 0.2.30 and restart it** (hosted: restart the game), so it can
  load the new part of the mod. The minimum Kiln version is unchanged: **0.2.0-dev.31.35**.

## 0.2.29
- **Skipped tree drops no longer go into your bag when you walk near them.** With **Trees with skipped items:
  Cut down, leave skipped items on the ground** chosen, the game's own collection of loose loot could still take
  the wood, twigs or resin you skipped. That path now follows your skip list, only list or gather focus too.
- **The area-loot key leaves those items too.** While the choice is in effect, skipped loose items stay behind
  whether you walk near them with the game's **auto-collect loose loot** option on or hold the **area-loot key**.
  This applies wherever the items came from, not only trees. **Press E on an item to take it yourself.**
- The choice is still off by default and needs auto loot, smashing and tree felling on. Your other items, chests,
  corpses and plant harvests are unchanged. On a server, update the server to 0.2.29; the minimum Kiln version is
  unchanged (0.2.0-dev.31.35).

## 0.2.28
- **Trash heaps, junk piles and old tool racks are emptied** (reported by IamSky009). The heaps you search in
  scavenger and Vukah camps and in ruins, and the racks of old tools in mines, were never touched: the mod neither
  opened them nor broke them, and what was inside (often flint or scrap) stayed there until you searched them
  yourself. They now count as containers under **Chests and containers**, like cupboards and shelves: the mod
  searches them and takes what is inside, and anything on your skip list stays in the heap. Once a heap is empty it
  goes, as when you search it by hand.
- **Trash heaps with a bomb in them stay.** The scavengers' rigged heaps blow up when they go, so the mod leaves those
  to you, as it does locked chests.

## 0.2.27
- **New switch: "Bombs and explosive arrows mine"** (F8 > Smashing, under "Your bombs and arrows"). With it on, what
  your bombs and explosive arrows blow out of the ground goes into your bag, as if you had dug it with your pickaxe:
  stone, dirt, ore and the other ground materials, in the game's own amounts for each material. A bit left over from
  one blast counts toward your next one.
- **The game's digging is untouched.** The mod only checks the ground before and after a blast; it never stops or
  repeats the dig. A failed check or a busy server can lose the extra materials, never the crater. Built blocks give
  nothing extra.
- **No double credit for overlapping digs.** If another blast, pickaxe or building edit overlaps the check, the blast
  gives no extra materials. It can give less in that rare case, never count the other dig's materials too.
- **Full bag:** the materials that do not fit drop at the blast. If the game cannot make the drop either, those items
  are lost. Blast work is limited to 64 queued or running digs and eight new ground checks per server step.
- **Off until you turn it on.** Hosts can switch it off for everyone with **Mining with blasts allowed** on the World
  page (`allowBlastMining` in `kiln-auto-loot-server.json`).
- On a server it is the server's version that counts: the server needs 0.2.27, and each player turns the switch on in
  their own F8. `kiln/logs/kiln.log` says at the start of each world whether blasts can give materials there. With the
  counter log on, `kiln-auto-loot.log` gets a `blast:` line for each blast, saying what it removed and what it gave.
- Thanks to Pawz for the idea.

## 0.2.26
- **Elites get their own switch.** "Bosses and elites" is now two switches on the F8 Containers page: **Bosses and mini
  bosses**, and right under it **Elite enemies**. Keep bosses off to loot their good drops yourself, and still let the
  mod empty elites with everyday loot, such as an armoured scavenger elite, or the other way round. "Loot corpses only"
  follows both the same way, for the corpses and for what they drop on the ground. A boss or mini boss that is also an
  elite counts as a boss.
- **Nothing changes when you update**: Elite enemies starts at whatever your Bosses switch was, in your settings, in
  every saved profile and in a server's defaults for players without the mod. A player still on an older version
  keeps elites with their Bosses switch. On a server that hasn't updated yet, elites follow Bosses and mini bosses,
  and the window says so under Elite enemies.
- **The chosen button is easy to read.** In F8, the chosen option under "Trees with skipped items" and the chosen spot
  of the Skipped note showed white text on bright gold. They now show dark text on it (or light text, if your look's
  highlight colour is dark).
- Thanks to HadToRegister for both.

## 0.2.25
- **New choice: "Trees with skipped items"** (F8 > Smashing, right under "Cut down trees"). **Leave standing** keeps
  0.2.24's way: a tree that would give something on your skip list stays up. **Cut down, leave skipped items on the
  ground** brings those trees down too, and what you skip stays where it falls: say you skip Twigs and Resin, you get
  the logs and the twigs and resin stay on the ground. A tree that gives nothing you take still stays standing.
- **Good to know before you pick Cut down:** while it is chosen, skipped items no longer fly to you when you walk over
  them, wherever they come from, not only from trees; press E to take one. With Only chosen or F11 gather focus on,
  that means everything you don't take.
- Leave standing is the default, so nothing changes unless you pick it. It needs "Cut down trees" on. On a server that
  can't keep items on the ground this way, trees with a skipped item stay standing as before; `kiln/logs/kiln.log`
  says which at the start of each world, and has a `pickup:` line (at most once a minute) while skipped items are
  being kept on the ground. With the counter log on, its counter line now ends with `pickupHeld=`.
- Thanks to IamSky009 for the idea.

## 0.2.24
- **"Cut down trees" now listens to your skip list.** The game hands everything a felled tree gives (logs, twigs,
  resin) straight to whoever brought it down, so with Logs, Twigs or Resin on your skip list they still landed in your
  bag. Now a tree, stump or log that would give anything on your skip list stays standing, the same way a bush or crop
  with a skipped harvest is left alone. Trees that give nothing you skip come down as before.
- **With "Only" chosen**, only trees that give something on your only list come down; with F11 gather focus on, only
  trees that give the focused item.
- With the counter log on, `kiln-auto-loot.log` gets a `smash:` line for each kind of tree left this way, saying which
  item kept it standing.
- Thanks to IamSky009 for the report.

## 0.2.23
- **Put the Skipped note where you want it, in the size you want.** F8 > Filters, under "Note when something is
  skipped", now has "Skipped note: place and size". Pick a corner of your screen on the small screen picture (top
  left, top right, bottom left or bottom right), then move it away from that corner with the two sliders, or press
  "Move on screen" and drag a sample note with the mouse to any spot: it is saved when you let go. The Size slider
  makes the note's text, bar and box smaller or bigger (50 % to 200 %). "Reset position" puts it back where Kiln
  shows its notes. The note always stays fully on your screen, at any resolution and UI scale.
- **Nothing changes until you pick a place.** By default the note is Kiln's own, where Kiln shows its other notes,
  exactly as in 0.2.22. Only the Skipped note moves; the other notes (inventory full, auto loot on or off) stay with
  Kiln's. Your choice is saved in your own game (`kiln/config/kiln-auto-loot-popup-client.json`), for every world and
  server, and is not part of a profile.
- Thanks to HadToRegister for asking for it.

## 0.2.22
- **Closed doors now count for "Only what I can see".** Line of sight only saw terrain and building blocks, so Auto
  Loot took (and smashed) things behind a closed door. With Kiln 0.2.0-dev.32.12 or newer on the server (your own game
  when you host), a closed door hides what is behind it, and an open one does not: open the door and the room is
  looted. When the server cannot tell whether a door on the way is open, what is behind it is left alone until it can,
  as for any line-of-sight check without an answer. Doors, gates and hatches all count, for looting and for smashing.
- **With an older Kiln nothing changes**: line of sight sees terrain and building blocks only, as in 0.2.21.
  `kiln/logs/kiln.log` says at each world's start which way it goes (`line of sight: sees doors` or `line of sight:
  voxels only`, with the reason). No setting or default changed.
- The counter log shows `sightDoor=` (things a closed door hid) and `sightDoorWait=` (checks asked again a moment later
  while the server was refreshing its list of doors). `/autoloot near` and the "not looked into" lines in `kiln.log`
  name the door.

## 0.2.21
- **Less work for the server step, and far less garbage.** Every 100 ms the scan looks at every loot candidate in the
  loaded world. It made a small object for each one, about 1.3 MB per scan in a big world (12,000 candidates), so the
  game had to clean up several times a second. That garbage is gone (about 27 KB per scan now), and the scan's own
  work per candidate is about half what it was. What is looted, and when, is unchanged: every candidate is still looked
  at fresh in every scan. Thanks to HadToRegister for the detailed reports.
- **F9 no longer waits for the profile file.** The profiles are now saved in the background. On a slow or busy disk,
  that save used to hold the hosted game's server step (129 ms in one report). The settings file itself is still
  written by Kiln at once.
- **A slow game call is named.** When one server step of the scan takes over 50 ms, the "slow scan" line in `kiln.log`
  now names the slowest game call among the targets and its entity, with the time per kind of call. The counter log's
  timing line lists the targets' calls of each 5 s.
- **Fixed: "Only what I can see" let things through when line of sight had no answer.** When the check could not
  answer for a target (part of the world not loaded yet, for example), the height window decided instead, and its
  default is no limit. Now that target is left alone until a check answers, for looting and for smashing. Without a
  line-of-sight check on the server, the height window still decides. The height defaults are unchanged. Line of sight
  only sees terrain and building voxels, not doors or other props, so a closed door does not hide what is behind it.
  Thanks to HadToRegister for the report.
- **Line-of-sight checks without an answer are counted.** The counter log shows `sightUnknown=` for looting and
  `smashSight=visible/hidden/unknown/later` for smashing, and `kiln.log` says once per world when smashing first gets
  no answer. A check that Kiln refuses for this step's budget (`FrameBudget`) is asked again in the next step instead
  of counting as "no answer".
- The counter log is written in batches, not one file write per line.
- **Loot Leveler now sees the gear Auto Loot takes out of chests and corpses.** When your skip or only list, a quest
  item, the rarity rule or a bag rule leaves something behind in a chest or corpse, Auto Loot moves the rest out stack
  by stack. Those moves came without the game's pickup notice, so Loot Leveler (and any other mod that reacts to what
  you pick up) never saw that gear, and it kept its old level. With Kiln 0.2.0-dev.32.11 or newer each of those stacks
  now arrives the way the game's own loot-all brings it: Loot Leveler levels the gear, you see the game's "+N" popup for
  it, and the game marks the item as obtained, as for anything you pick up. Thanks to Gorelash for the report.
- What stays behind is decided exactly as before: the skip and only lists, quest items, "Gear from this rarity on" and
  the bag rules. Every stack that moves goes this way, gear or not, as the game's loot-all of the same stacks would. A
  chest or corpse that gives everything is still emptied by the game's own loot-all, as before.
- **With an older Kiln nothing changes**: the moves stay plain moves, as in 0.2.20, and Loot Leveler sees only what the
  game's loot-all brings. `kiln.log` says at each world's start which way it goes there (`slot moves: like a pickup` or
  `slot moves: plain`, with the reason).
- **Changed: salvage rules only mark; you salvage marked gear yourself.** A rule never destroys anything by itself
  any more, whatever its action said, gear picked up from the ground included: gear a rule matches is marked (red in
  the Salvage tab), and you salvage it there when you like. Salvage destroys items, and the server cannot yet prove in
  every case that a piece was never yours: you or another player may have put it into a chest or corpse (also before a
  server restart or right after joining), a piece can go into a chest and back in a moment, and a mod can drop gear it
  took off a player as a loose item. **Automatic salvage comes back once Kiln can prove an item's history** at the
  moment of the take. Until then the window has no "What a rule does" choice; a "Salvage" choice saved in your settings
  file stays there and does nothing. `kiln.log` says at each world's start `salvage rules: mark only`.
- **Salvage rules only touch gear they can name exactly as world loot.** Salvage destroys items, so a rule now acts on
  a piece only when the server knows that very item (its item entity and Kiln's stamp on it) came out of world loot:
  off the ground (below), or out of a world chest or corpse: one Auto Loot moved, or one in a chest or
  corpse that you or Auto Loot opened or looted, followed into your bag. Nothing is guessed any more from the slot a pickup landed in or from gear that appeared
  around then, so your own gear can never be taken for new loot (for example a sword of yours put into the slot where
  looted gear had been, or one taken out of your own chest at that moment).
- **Changed: Loot Leveler's levelled copies don't meet salvage rules yet; a future Kiln/Auto Loot release links them
  exactly.** Since 0.2.10 the rules took Loot Leveler's new copy of looted gear by guessing which new item had replaced
  the looted one; that guess is gone, and a copy cannot be told apart from gear of your own for sure, so the rules leave
  it, also when its rarity changed (`kiln.log`: `left before it settled`). Mark or salvage such gear in the Salvage tab.
  Gear any other mod gives you is never touched either.
- **Gear you pick up loose from the ground meets the rules again on Kiln 0.2.0-dev.32.11 or newer**, as in 0.2.20
  (`(pickup)`), now as that very item: Kiln tells the server about every item you receive, and that the game made this
  one at the pickup. Enshrouded has no way to drop gear on the ground: your death drop is a grave, and gear out of a
  grave, a chest or another player's hands never counts as a ground pickup. With an older Kiln gear from the ground is
  left to you. `kiln.log` says at each world's start which way it goes (`items received: on`
  or `items received: off`, with the reason).
- Each piece of gear meets the rules once: one that was ruled, or left your bag before it settled, is not taken in
  again when it comes back through world loot later, nor is one that was still settling when you left the server.
- **Your own gear isn't marked when it comes back out of world loot**: a sword you carried (or just crafted or
  received) that you put into a world chest or corpse is left alone when Auto Loot moves it out again or you take it
  out by hand, and so is a piece another player took out of a world chest and put back. With Kiln 0.2.0-dev.32.11 or
  newer the server also counts gear you received a moment ago. The server remembers this until it restarts; after a
  restart such a sword may be marked. Nothing is saved on your items for it.
- **The salvage you start takes gear with Kiln's checked take (Kiln 0.2.0-dev.32.11 or newer).** A gem put into an
  item (at a Shroud Forge, or by a mod) in the moment between the server's last check and the take itself went with the
  item (0.2.20 too). Kiln's checked take reads the item's gem slot again inside the take and takes nothing when a gem is
  in it or it cannot read it: the item stays, with its gem. **On an older Kiln** (or where Kiln says its checked take
  does not run) a salvage you start takes as in 0.2.20: the item is still checked for a gem right before its take, but
  a gem put in during the step before the game runs the take still goes with it. `kiln.log` says at each world's start
  which way it goes (`salvage takes: checked` or `salvage takes: plain`, with the reason).
- **The salvage you start takes only the very items your Salvage tab showed.** Each row now names one particular item
  (its item entity and Kiln's stamp on it), and the server reads that back: if a piece you asked for is gone while an
  earlier one is being taken and a new item gets its id, the new one is skipped, never salvaged in its place (0.2.20
  went by the id alone). The server also takes only gear from the backpack of the player who asked: another player's
  gear, a chest's, or an id it never gave is skipped. Mixed versions: a 0.2.20 game with a 0.2.21 server works as
  before (the game sends back what the server gave it); a 0.2.21 game with a 0.2.20 server salvages as 0.2.20 does; a
  request by a bare item id (an older server's window, or a made-up one) salvages nothing, and `kiln.log` says so.
  Gear without a Kiln stamp can be marked and kept, not salvaged.
- Salvage fixes: gear that arrives while the server switches salvage off (or the trash check finds a mismatch) is no
  longer marked or salvaged a moment later; a salvage you asked for that is still running stops before its next item
  when the server switches salvage off, and takes nothing more (runes already owed are still paid; a 0.2.20 game shows
  the reason as `salvageBlock.Stopped`); an item you keep, socket a gem into, wear or move while its runes are being
  checked is no longer salvaged; Keep, Mark or Unmark on an item at the very moment it is being taken is refused (the
  row says "being salvaged - try again in a moment") instead of showing as done while the item still went; an item
  the game gives the id of another one is never taken for it; and with an older Kiln, gear Auto Loot moved out of a
  corpse that vanished right after still meets the rules.
- Gather focus (F11) learns the item you took by hand only from what you took: the same item arriving from a chest
  Auto Loot empties at that moment no longer counts as your pick, and two quick hand takes of the same item no longer
  lose the first.
- Requires Kiln 0.2.0-dev.31.35 or later (unchanged). For Loot Leveler to see the gear, for the salvage rules to mark
  gear from the ground, and for salvage's checked take, the server needs Kiln 0.2.0-dev.32.11 or newer (your own game when you host). The updated game needs 0.2.0-dev.32.8 or later in the game and
  0.2.0-dev.32.4 or later on a dedicated server (unchanged).

## 0.2.20
- **New switch: Loot corpses only** (F8 > Looting, right under Auto loot). One switch for players who only want enemy
  loot: Auto Loot empties the corpses of defeated enemies and takes what they drop, and leaves everything else. Nothing
  else is picked up from the ground, no plants, crops, critters, fish, farm animals or chests are touched, and nothing
  is smashed or cut down. Before, that took about twelve switches. Thanks to p0nx77 for the idea.
- Bosses, mini bosses and elites still follow **Bosses and elites**, their drops too. The corpse radius, "Wait before
  opening", "Leave quest items", your skip or only list, the rarity rule and the bag rules all still count.
- **What enemies drop on the ground counts as theirs.** Some big Shroud enemies (heavies, berserkers, heavy mages,
  monstrosities, the Shroud cyclops, critter queens) throw part of their loot on the ground where they fall, and fog
  nest drones drop Archaic Essence orbs. With Loot corpses only on, those drops are taken with the corpses (the orbs
  always; the other drops when they lie within a few meters of where an enemy fell, since trees and barrels drop the
  same kind of pickup). Without the new switch nothing changes: they stay ground loot, as before.
- Your other switches keep their settings while it is on: the window shows them greyed out with a short note, and
  turning Loot corpses only off brings your setup back exactly as it was. It is saved in your profiles like any other
  setting.
- On a server the server's Auto Loot needs 0.2.20 as well; with an older one the window says "the server uses off"
  under the switch.
- Requires Kiln 0.2.0-dev.31.35 or later (unchanged); the updated game needs 0.2.0-dev.32.8 or later in the game and
  0.2.0-dev.32.4 or later on a dedicated server (unchanged).

## 0.2.19
- **Logs, stones and everything else lying loose are picked up again on the updated game.** Enshrouded's update of
  2026-12-01 renamed the part of the game data that says "this is an item to pick up" (PickupItem became
  RuntimePickupItem), and 0.2.18 still looked for the old name. On the updated game it therefore did not know about a
  third of the game's lootable things: the loose logs a tree drops, the loose stones a boulder drops, hardwood, resin,
  twigs and mushroom drops, rocks and sticks the world placed, free-swimming fish and collectibles. It only took the drops
  that carry their own item, so chopped wood and boulder stones were picked up only some of the time and the rest stayed
  until you walked over them (thanks to Nyssara for the report). The mod now reads either name, so on the game before
  the update everything works as before.
- The first start after the update reads the game data again (a few seconds on a worker, as after any game update);
  the old cache file of 0.2.18 is removed.
- Logs that hang in the air after a tree falls are the game's own (they float in the game without mods too). Auto Loot
  takes them when they are within your radius and, with "Only what I can see", in your line of sight.
- Requires Kiln 0.2.0-dev.31.35 or later (unchanged); the updated game needs 0.2.0-dev.32.8 or later in the game and
  0.2.0-dev.32.4 or later on a dedicated server (unchanged).

## 0.2.18
- **Loads again on the updated game.** Enshrouded's update of 2026-12-01 (client 27063612, dedicated server
  27054986) changed how the game stores an item lying on the ground, and Kiln refused to load 0.2.17 there:
  `it was built against game types this game build changed (KilnAutoLoot.dll: Kiln.Ecs+PickupItem.itemId
  (Ecs.HashKey32) is gone ...)`. The mod now reads a ground item by name, from the game's own type table, on whichever
  game build runs, so no field of one game build is compiled into it. On the game before the update it works as
  before.
- **Ground items are found on the updated game.** There the game keeps a loose item in a new place
  (DynamicRuntimePickupItem) and no longer in PickupItem; the mod looks for loose items where the running game keeps
  them, so things lying around, drops from barrels and trees, and items you drop are picked up as before.
- **Items the world placed count as their own item.** On the updated game a rock or stick the world placed no longer
  says which item it is (the game gives its template's item when you take it). The mod now does the same, so your
  skip list, only list, F11 gather focus, carry limits and bag rules judge it by the item you will get.
- `kiln.log` says once per world where the mod reads ground items (`ground pickups: ...`), or why it cannot.
- Requires Kiln 0.2.0-dev.31.35 or later (unchanged); the updated game needs a Kiln that knows it: 0.2.0-dev.32.8 or
  later in the game (it brought Kiln's game data for client 27063612), 0.2.0-dev.32.4 or later on a dedicated server.

## 0.2.17
- **Furniture a player built is never smashed, anywhere.** The game marks every piece a player builds; the mod now
  reads that mark (Kiln's `Build.Prop`, already in Kiln 0.2.0-dev.31.35) and never smashes such a piece, inside or
  outside a base, whatever the switches. Before, "Also buildable furniture" on smashed buildable furniture well away
  from bases without knowing who placed it.
- **Barrels, bales and tables the world placed break like any barrel.** A stack in a ruin often mixes plain barrels
  with ones players could build too; with "Also buildable furniture" off only the plain ones broke and the rest stayed.
  What the world placed now counts as plain, with the switch on or off; near a base it still stays, as before.
- **A note, once ever, when furniture stays.** The first time a player's furniture in your reach stays, a short note
  says so (it never comes again, also not after a restart). On a server whose Kiln cannot tell who placed a prop the
  switch still decides, as before; there the note names the way to it (F8 > Smashing > Also buildable furniture).
  Players with 0.2.16 or older see nothing new and get no errors.
- With the counter log on, `kiln-auto-loot.log` says when a piece stays because a player built it, and the world's
  start line in `kiln.log` says whether who placed a prop can be read.
- The mod now has its own icon in the Kiln Launcher and in Kiln's in-game menu (Kiln 0.2.0-dev.32.2 or newer).
- Asked by HadToRegister; thanks for the report and the ideas.
- Requires Kiln 0.2.0-dev.31.35 or later.

## 0.2.16
- **The counter log says when your skip list leaves a crop or plant.** With the counter log on, `kiln-auto-loot.log`
  gets one line for each kind of crop or plant left because something it gives is on your skip list, naming the
  item (a planted berry bush gives Purple Berries). After you change your settings the line comes again for anything
  the list still leaves, so a log shows whether an edit worked (up to 200 of these lines per world, so a busy server's log
  stays small). With the counter log off nothing is written.
- **The settings line in the counter log shows your whole skip list.** It was cut after 80 characters; now only a
  very long list is shortened (after about 4,000 characters, saying how many entries more it has).
- Nothing else changes: a crop whose harvest is on your skip list still stays, as before.
- Thanks to HadToRegister for the report.
- Requires Kiln 0.2.0-dev.31.35 or later.

## 0.2.15
- **Archaic Essence orbs in the Shroud are picked up with Wood Logs on your skip list.** The little glowing orbs
  some Shroud creatures leave name Wood Logs in the game's data; the game gives each its Archaic Essence only when it
  drops. The skip list went by that name and left every orb. Things dropped on the ground are now judged by the item
  they really carry, so the orbs are taken and your Wood Logs still stay where they lie.
- **The crates, sacks and bags of scavenger camps break too.** Their names say "enemy camp", and the mod kept anything
  with "enemy" in its name whole (that word is meant for spawners and nests). The plain crates now break like any
  other; the camp crates, sacks and bags players can also build break with "Also buildable furniture" on, away from
  a base. Beds, lights, tents, banners and cages stay.
- **The counter log says why something was not smashed.** With the counter log on, `kiln-auto-loot.log` now has a
  line when you step into a base (nothing is smashed there) and one for each kind of buildable furniture left
  standing, saying whether "Also buildable furniture" is off or you are near a base.
- Thanks to HadToRegister for the reports.
- Requires Kiln 0.2.0-dev.31.35 or later.

## 0.2.14
- **Uses Kiln 0.2.0-dev.31.35's display names; needs Kiln 0.2.0-dev.31.35 or later.** Kiln 0.2.0-dev.31.35 gives every
  item a display name, making one from the item's internal name when nothing names it. The mod now asks Kiln where a
  name comes from (DisplayNameSource) and takes Kiln's catalog names only for items a source really names. A server
  whose catalog names nothing still gets its item names from Kiln's text catalog, as before, instead of names made
  from internal names.
- Requires Kiln 0.2.0-dev.31.35 or later.

## 0.2.13
- **Plants and corpses are collected again with "Keep bag slots free" on.** With the setting at anything above 0,
  bushes, herbs, reeds, ripe crops and the piles creatures leave (bones, bat fur, critter parts) were never collected,
  while things on the ground were. These have no inventory of their own that the mod can look into before taking
  them, and the setting refused everything it could not count. The game data says what each one gives and how much
  at most (with your world's Loot Amount): a stack you carry is topped up when it has room for all of that, and
  everything else needs a free slot above the ones you keep, so a nearly full stack never spills into a kept slot.
  Plants, crops, piles and corpses are now collected until only your kept slots are left, as the setting says.
- **Kept slots are backpack slots.** Empty slots on your action bar counted as free bag slots, so with a few of them
  empty the mod could fill your whole backpack, and loot it tried to move from a corpse into the action bar was
  refused by the game. Only the backpack counts now. Stacks on your action bar are still topped up by what the game
  hands over itself (things on the ground, plants, piles, a corpse or chest taken whole), also with "Only fill stacks
  I carry", as before.
- "Only fill stacks I carry" and carry limits still leave plants, crops and piles whose amounts cannot be seen, as
  before (they count items, not slots).
- Thanks to Celphia26 for the report.
- Requires Kiln 0.2.0-dev.30.6 or later.

## 0.2.12
- **Smashing keeps up again.** In a ruin, with many props out of sight close by (the next room, a cellar or the floor below, all within your radius), smashing could stall: one barrel broke, then nothing for a minute or more while barrels stood in plain view right next to you. Each second the mod started again at the nearest props, the game's line-of-sight checks for that moment ran out on the ones you can't see, and it never got to the ones you can. It now carries on in the next moments where it stopped (judging reach from where you are then), so everything in view gets its turn: a room full of barrels, crates and urns breaks within a few seconds, up to four a second, nearest first, as designed. While you stand still, something out of sight is checked again only after 5 s, so the mod gets on to what you can see sooner.
- **Smashing leaves the game's line-of-sight checks to other mods and creatures.** The game allows only so many of these checks in a moment, shared by every mod and every creature's sight. Smashing now uses at most a quarter of them in any moment, all players together, and players take turns, so one player's ruin can't hold up another player's smashing. Server time stays bounded: each prop in reach is looked at once a second at most.
- **Barrels on a stack or a shelf are seen.** The check looked at a point well above each prop, which under a low ceiling is in the ceiling, so stacked barrels and things on shelves counted as out of sight. It now looks at the prop itself first, then at the point above it. Behind a wall or under the floor stays out of sight.
- **A check that can't answer no longer turns "Only what I can see" off for everything.** When the game couldn't answer one check (a part of the world not loaded yet), smashing went by the height window alone for 5 s and could break things behind walls and under the floor. Now only that one prop waits for the height window, and only when the check of the point above it can't answer either (if that one meets a wall, the prop stays whole); everything else still goes by what you can see.
- The **Smash things around me** help now says that off means nothing is broken at all, and that the switches below it need it.
- Thanks to HadToRegister for the report and for comparing it with Auto Loot Plus.
- Requires Kiln 0.2.0-dev.30.6 or later.

## 0.2.11
- **Fire fly swarms without their pickup part are collected.** In some setups the game data shows the fire fly swarm (`Lootpickup_Scatter_VFX_Bait_T1_Fire_Fly_Above`) without the pickup part it normally has, and Auto Loot left it out of its table. A bait swarm is now recognised by what it is (its stock of fishing bait, the game's loot offer, no model, no creature) with or without that part, and taken as a critter like the others. Nothing else is classified differently. Thanks to Tyrion67 for the report and the kiln.log line.
- Requires Kiln 0.2.0-dev.30.6 or later.

## 0.2.10
- **Salvage rules now work with Loot Leveler.** Loot Leveler swaps looted gear for a new copy at your level as it lands, so the rules never saw that gear. New gear now waits a moment (1.5 s) before the rules look at it; if another mod replaced it in that time with a copy of the same kind and rarity, the rules take the copy as the same world loot. Rules on the level also see the level after the change now. Thanks to netjunk for the report and the idea.
- Requires Kiln 0.2.0-dev.30.6 or later.

## 0.2.9
- Fixed Vukah Rangers spawned from `Base_Enemy_Vukah_Ranger` being skipped before the sight check. Dead Rangers now use the normal corpse visibility and stack filters.
- **F8 → Where & bag → Show corpse sight rays (debug)** draws red rays and marks voxel hits in single-player and worlds you host. Off by default; no extra rays or changes to loot rules when enabled.
- Requires Kiln 0.2.0-dev.30.6 or later.

## 0.2.8
- **Corpses and chests are checked stack by stack.** The skip list, only list and gather focus no longer rule out a readable container based on its expected loot. This lets Auto Loot take useful drops from a corpse even when its listed loot is on your skip list. Skipped items stay behind, so the corpse can remain visible. Creature piles whose contents the game only hands over all at once still use their listed loot.
- **Corpse visibility checks several points, not just one.** If terrain or a wall blocks one point, a clear line to another point can still make the corpse lootable. “Only what I can see” now defaults to on. The height window defaults to no limit and applies when sight is disabled or a check can’t answer. Settings still using the old defaults migrate once; custom settings and settings received from older clients are preserved.
- Fixed missed corpses when the game reuses an entity ID. More of the scan work is spread across server steps, and unsuccessful stack moves wait before retrying.
- Use `/autoloot near` to see what Auto Loot finds nearby and why it takes or leaves it. `kiln.log` also records why a corpse or chest was skipped, what stayed inside, and whether stack moves completed.
- Unknown fishing-bait swarms now log the classification details needed to investigate reports like missing maggots. This does not change which bait is picked up.
- Requires Kiln 0.2.0-dev.30.6 or later.

## 0.2.7
- **Farm animal produce** (new switch, off by default; contributed by potter420, pull request #3): the milk, wool and
  other produce your grown farm animals (goats, yaks, ...) have ready is collected within your main radius, the same
  way the game's Collect does, with the game's own pickup note. The mod takes only what waits in the animal: it never
  presses E on an animal, so babies are never grown up and nothing is petted. The skip list, the only list and the bag
  rules apply as for chests. Animals are looked at once every 5 s (they refill in minutes). On a server, only players
  whose user group may access inventories (canAccessInventories) get produce, the right the game asks for at a chest.
- **Fish: the switch now says what it does** (reported by zaunfink): with Fish on, no fish were taken and kiln.log
  said nothing about fish. The fish you see at a fishing spot are not in the water until one bites your rod: the game
  makes the fish when it bites, and its item only once you land it, so there was never anything to take there and the
  mod never saw a fish. What the mod takes are the fish swimming free, the ones you can grab by hand while swimming
  (Shimmerfin and Lakehopper, mostly in the Veilwater Basin's lakes), within your main radius and the height window.
  The setting's text says so now.
- With Fish on, kiln.log has one `fish:` line for each fish you pass (taken, or why not: too deep or too high for the
  height window, beyond the main radius, a list), one when the game did not hand a taken fish over, and one for each
  fishing spot in your reach, saying its fish come only with a rod.
- Fish you release into a pond (a raw fish's Release) stay there: with Fish on, the mod took them straight back.
- Built for Kiln 0.2.0-dev.30.6.

## 0.2.6
- **No more multi-second freezes when you arrive somewhere new** (reported by HadToRegister): the first auto-loot look
  around after a fast travel (Flame Altar, with the map open for a while before) held the server for 5.3 s on a slower
  PC, and walking into a village full of props held it 3.6 s while the mod looked for things to smash. The mod now
  spends at most about 4 ms of a server step on its look around: what it has not looked at yet (a whole new place at
  once) is looked at in the next steps, nearest first, so nothing near you waits. Smashing looks at the nearest props
  first and stops once it has the four it hits; a prop's type is read once and kept while it stays in reach.
- If a step is slow anyway, kiln.log says so (at most once a minute): a "slow scan" or "slow smash" line with the time,
  which part took it (finding things around you, reading a new thing's type from the game, the loot rules) and the
  counts. Please send kiln.log if you see one.
- The timing line of counterLog says how many server steps the slowest scan was spread over (steps=).
- **Rules for new gear see locked chests and camp junk piles as world loot** (reported by netjunk): gear from a
  locked world chest you open with a key or lockpicks, and from the searchable heaps in camps and mines (scavenger and
  Vukah trash heaps, wooden junk piles, old tools), was left as "came from a tombstone or a chest that is not world
  loot". Auto Loot itself still leaves these to you (it never opens a locked chest or a heap); only the rules now count
  what you take from them.
- **"Ripe crops in a base" now covers everything you plant there** (reported by netjunk): planted algae was still
  harvested in a base with the switch off. Algae, wheat, pumpkins, papyrus, daylilies, cattails, reeds, taro, ginger,
  shiitake, beans, thyme, pomegranates and the bushes you can plant grow into the same plants the world has, so the
  mod saw them as wild plants ("Plants and bushes", pumpkins as ground loot) and never asked the base switch. In or
  near a base they now count as crops: "Ripe crops in a base" and the crop radius decide. Out in the world nothing
  changes for them.

## 0.2.5
- Fishing bait above or below you is picked up within your main radius; the height limits apply to everything else.

## 0.2.4
- kiln.log now says what happened to each critter (fishing bait swarm: fireflies, moths, grasshoppers, scarabs,
  pillbugs, frogs, maggots) you pass: one line each with its name, distance and height, and either "loot sent" or why
  it was left (Critters off, beyond the main radius, outside the height window, skip list, only list, gather focus, a
  bag rule, not in plain view). If a swarm is still there 2 seconds after its take was sent, one more line says the
  game did not hand the bait over. A bait swarm the mod's table does not know is named once too. At most 200 such
  lines per world. The counter line (counterLog) counts critters as seen/sent/still there.
- kiln.log's "world up" line names the right version again (0.2.3 still said 0.2.2).
- Nothing else changes: this build is for finding out why a player still sees fishing bait left on 0.2.3. Please send
  kiln/logs/kiln.log after walking past some frogs, maggots or fireflies.

## 0.2.3
- **Critters**: fireflies, moths, grasshoppers, scarabs, pillbugs, frogs and maggots (the fishing bait you catch) are
  picked up as you walk past, with their own switch "Critters (fishing bait)", on by default (asked by Tyrion67). The
  mod knew them before but treated them like bushes: it pressed "accept" first and waited up to 3 seconds per try
  before taking them, so you had walked on before they came. They are now taken at once, like mushrooms, which they
  are built like. Only the bait swarms count: animals, pets, farm animals, thrown animal bait and quest things never.
  They use the main radius, and the skip list, only list and gather focus see them as the bait they give.
- **Ripe crops** has two switches now (asked by netjunk and ramabbott): "Ripe crops in the world" and "Ripe crops in
  a base" (while you are in or near a base, where fields may be decoration). Both are on by default; switch the base
  one off to leave your fields to you and E. The Ranges page's crop radius is for both.
- Your settings carry over: whatever "Ripe crops" was before goes to both crop switches, and "Critters" starts as
  "Plants" was (they were part of plants before). This goes for your settings file, your profiles, the server's
  defaults for players without the mod, and a player's game that is still on 0.2.2.
- "Plants and bushes" no longer lists fireflies: they are critters now.

## 0.2.2
- Rules for new gear see what you loot from the world, whatever way it comes. 0.2.1 only took gear whose source the
  mod had watched being opened in the last 3 seconds, so most loot was left ("its source ... is no world loot the mod
  saw"): chests in ruins and dungeons emptied by hand, loot bags, items that spill out as pickups, enemy drops. Now
  every source counts except crafting, another player (trades and gifts), and any tombstone or chest that is not world
  loot (a chest you built, a station): those stay out, also after a tombstone is gone.
- New gear that lands on the action bar is marked by a rule too (it stays there unsalvaged; the mark shows once you
  move it into the backpack). Before, the rule skipped it.
- Grenades and other gear without upgrades no longer fill kiln.log with "rules leave" lines.
- Salvage tab: the Mark and Keep buttons come first in each row, so a long name no longer pushes them out of reach.
  New "Mark all" marks every listed piece that may be salvaged (never kept, worn or quest items, nor gear with a gem);
  the confirm still lists everything before anything is salvaged.

## 0.2.1
- Salvage works for the player who hosts the world. In 0.2.0 "Salvage marked" did nothing there and said "1 skipped
  (moved or changed)": the game records no Steam id for the hosting player (only for players who join over the
  network), and the mod would not salvage for a player it could not name in its ledger. It now names the host, and a
  player without a Steam id by their account id; when neither is known the tab says so instead of "moved or changed".
- Rules for new gear now see what Auto Loot itself takes out of corpses and chests. In 0.2.0 they only saw gear that
  came with the game's pickup note (a loot-all, a take by hand), and most gear arrives through Auto Loot's own slot
  moves, which bring no such note. kiln.log now also says why a rule left a piece of gear ("no rule takes ...").
- Rules also see gear you take out of a world chest yourself, in its screen (dragging an item, Take all): that comes
  with no pickup note either. When you open a world chest or other world loot, the mod notes the gear in it and finds
  it in your backpack afterwards (for 2 minutes). Gear from your own chests, a tombstone, crafting or trades is still
  never touched, nor gear you carried before and put into the chest yourself.
- The level slider of a rule saves when you let it go, not at every step of the drag.
- kiln.log has one line per salvage request: how many were salvaged and skipped, and why.

## 0.2.0
- **Salvage**: turn gear into runes from F8's new Salvage tab (ideas by netjunk and HadToRegister). Mark items (their
  rows turn red), then "Salvage marked" with a confirm that lists the items and the runes ("Ask before salvaging", on by
  default). Keep protects an item from salvage and rules. The runes are what the game's own Trash gives (its formula,
  read from the game's data and settings); the first Trash you do by hand is compared with it in kiln.log, and salvage
  switches itself off in that world if they differ.
- **Rules for new gear** (none by default): weapons, shields, armor, rings or all gear up to a rarity and level are
  marked, or salvaged at once, when you pick them up from the world (corpses, world chests, the ground). Never what you
  already carry, gear from your own chests, tombstones, crafting, worn gear, kept or quest items, or gear with a gem.
- A salvage stays whole across a save: a ledger saved with the world settles an item taken just before a save (no item
  back, no runes twice; runes that did not fit are given once there is room).
- New key "Salvage marked gear" with no key by default; new world limit "Salvage allowed".
- Needs Kiln 0.2.0-dev.29.18 or later. The channel version is 3: a game with 0.1.x on a 0.2.0 server (or the other way
  round) gets the server's defaults, as without the mod.
- Not yet: red slots in the game's own inventory, a Salvage button in the chest screen, and the Salvage chest; they
  need Kiln changes.

## 0.1.8
- F9 stops smashing too: with auto loot off, barrels, crates, pots, trees and hives around you are left alone, whatever
  the smashing switches in F8 say. Before, F9 only stopped the pickups and things kept breaking around you. F9 again
  brings smashing back as you had it.

## 0.1.7
- The World tab can really be changed in the main menu now: in 0.1.6 it stayed read-only there ("Set by the server you
  play on."). Kiln runs a mod's queued work only while a world runs, and the step that opens the tab for editing was
  queued; on the title screen the mod now runs it itself, each frame.
- Changes in the F8 window in the main menu (switches, lists, profiles) are saved at once. Before, they waited for the
  next world, and quitting from the main menu lost them.
- The F8 item list fills in the main menu again (0.1.6 waited for a world to start).

## 0.1.6
- The game no longer waits for Kiln Auto Loot while it starts: the mod reads the game's data, sorts it and writes its
  cache in the background. On a hard disk this held the main menu's first frame for over 5 s after a Kiln or game
  update (the first start reads the game's data instead of the cache). Only the item names are still looked up on the
  game's thread, after such an update. The item list in F8 fills a moment after loading.
- The classification dump (counterLog) is written in the background as well.
- The World tab (stack size, backpack cheat, the limits) can be changed in the main menu: F8 there edits the settings
  the next world you host starts with, so a save loads with the stack size you want instead of you fixing it inside.
  Inside a world you host it works as before; on a server you joined it shows the server's values.

## 0.1.5
- Clearing the skip list or the only list asks once more: "Clear the list" turns into "Keep it" (where you just
  clicked) and "Really clear all N?" beside it. A stray click while the mouse misbehaves no longer empties a list.
- Undo next to the list puts it back as it was before your last change in the editor (a clear, an x, a group, a
  pick), also after the window was closed and opened again, until the list changes some other way (a profile switch,
  F9, an edit of the file).

## 0.1.4
- Old books lying in villages and ruins (the world's furniture that gives Old Books) are no longer picked up: built
  around, they are part of a base's décor, and the mod took them. A new switch, Old books (F8, Looting), takes them
  again out in the world; even then they stay while you are in or near a base. It is off by default. E takes them
  either way, and books you build yourself were never taken.
- Counter log: the settings line names the oldBooks switch, and the pickups part shows how many books were left near
  a base (decorLeft).

## 0.1.3
- Next profile has no key by default now (it was F10): XHL-Core opens its window on F10, and with Kiln Auto Loot
  loaded F10 never reached it. Give it a key in Kiln's Keys page (Kiln Auto Loot, Next profile) to switch with one
  press; a key you set there already stays as it is.

## 0.1.2
- Loose loot from broken barrels, crates and pots and from some resource nodes is picked up (string, torn cloth, flint
  and the like were left on the ground). Each piece is judged by the item it carries: the skip and only lists, gather
  focus, the Stones switch for stone, the Collectibles switch for finds; quest items stay.
- Counter log: the counters line shows how many of those drops were seen and how many were left because their item
  could not be read or is a quest item (generic=seen/left).

## 0.1.1
- Pressing or holding E takes anything again, whatever your switches, group ranges and F9 say: with a group switched
  off, a single press of E on a stone, a crop or a plant did nothing (and stones followed you). Switched-off groups are
  left by the mod only; holding E pulls them in as in the game without the mod.
- Bones, bat fur and critter parts that creatures leave are looted (hound bones in the Hollow Halls were always left).
- Counter log: the settings line names every group switch, the group ranges and the skip and only lists.

## 0.1.0
First release.
- Automatic looting around every player: loose things, finds, plants, ripe crops, fish; corpses, chests and heaps.
- Quest items and a skip list stay where they are; switched-off groups stay put even when you hold E (changed in
  0.1.1).
- Smashing of barrels, crates and ruins clutter, optional bee hives and tree felling; never inside a base.
- Bigger stacks and an optional backpack cheat.
- F8 settings window (English and German), F9 toggle, short notes; settings per player, limits per server.
- Built from the running game's own data: new crops and items of a game update are known without a mod update.
- Profiles with quick swap (F10, own keys) and six built-in ones; skip list or only list; gather focus on the item you
  last took by hand (F11); minimum gear rarity; a height window (4 m above and below by default); bag-aware taking:
  top up carried stacks only, keep free slots, carry limits per item or category.

Fixed since the test builds:
- Archaic Essence crystals are picked up.
- Boulders and stone mine carts are smashed only while both Stones and Things on the ground are on.
- One key press that reaches the mod twice counts once (the F8 window no longer opens and closes again at once).
- Nothing is looted or smashed for a player until their own settings have arrived, so the world's defaults no longer
  apply in the moment after loading in (a player without the mod gets the defaults after 10 s). A hosted game hands
  the host's settings over until they arrive.
