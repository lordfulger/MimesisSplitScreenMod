# SplitScreen for MIMESIS

Two players on one PC, one copy of the game, each on their own half of the screen. Use keyboard and
mouse plus one controller, or two controllers. Friends can still join online as usual.

**Bug reports and feedback:** https://github.com/lordfulger/MimesisSplitScreenMod/issues — open an issue
there and, if you can, attach `MelonLoader/Latest.log` (the mod's lines start with `[SplitScreen]`).
The source is in the same repository.

## Install

1. Install MelonLoader 0.7.1 or newer into MIMESIS (r2modman / Gale do this for you).
2. Copy `SplitScreen.dll` into `MIMESIS/Mods/`.
3. Only the PC doing split-screen needs the mod. Online friends, and the host you join, do not.

## Play

1. Get into a game on this PC: **host** one, or **join a friend's lobby**.
2. Once you are standing in the game, press **Start** on player 2's controller (or **F6**).
3. Player 2 appears next to you as a normal extra player and the screen splits.

Joining mid-dungeon can be refused by the host ("joining is locked"); add player 2 in the lobby or tram.

| Player 2 (controller) | |
|---|---|
| Left stick / right stick | Move / look |
| A | Jump |
| X | Use, open, pick up (whatever is under the dot) |
| B | Drop held item |
| RT / LT | Use held item / alternate use |
| Y | Reload |
| LB / RB | Previous / next item (next player while dead) |
| Click left stick | Sprint on/off |
| Start | Player 2's menu: look speed, invert, deadzone, controls, leave |
| Hold Back + Start | Leave |

| Keyboard | |
|---|---|
| F6 | Add / remove player 2 |
| F7 | Side-by-side ↔ top/bottom |

Settings live in `UserData/MelonPreferences.cfg` under `[SplitScreen]` after the first launch
(name, look speed, invert Y, which side, hotkeys).

The keys are also shown in a strip along the top of the screen in the lobby and tram; it hides
during a match. Set `ShowKeys = false` to turn it off.

## Player 2's own look (Mimesis Color Customization)

Copy `SplitScreenLooks.dll` into `Mods/` as well. It needs both SplitScreen and Mimesis Color
Customization 0.9.2; leave it out if you don't use that mod.

- Player 2 opens the color panel on their own look with **D-pad Up** on their controller, and only
  their controller works in it: left stick moves the pointer, **A** selects, right stick scrolls,
  **B** closes. It is drawn on player 2's part of the screen only, and player 1 keeps playing
  meanwhile. **F8** still opens the
  panel on player 1's look. Saved sets are shared, so player 2 can pick any of them.
- Like player 1's, it can only be changed between rounds. It is saved between sessions.
- Mimics can copy player 2's look.
- **Who sees it:** you two, and any other PC that also has `SplitScreenLooks.dll`. Players with only
  Mimesis Color Customization see player 2 in the original look, because that mod only reads looks
  for Steam accounts. Player 2's look is published as lobby member data under `mimesiscolors.p2`
  in the form `<player id>:<look code>`, ready for the customization mod to read directly.

## What to know

- **Hosting or joining both work.** When you host, player 2 lives inside your game. When you join
  someone else, the mod opens a second connection to that host for player 2. The host does not need
  the mod, but sees player 2 as an extra player with no Steam name, and can kick them like anyone else.
- **Player 2 takes a player slot** (the game's limit is 4 unless you also run a more-players mod).
- **One microphone.** Both of you are heard through player 1's mic, and other players hear it from
  player 1's position. Mimics learn it as player 1's voice.
- **One set of ears.** Sound is heard from player 1's position.
- **Other players see player 2 without a Steam name** (no Steam account behind it). On your screen
  the name is `<your name> (2)` or whatever you set in the config.
- **Menus, the shop and the pause screen belong to player 1.** Player 2 has a small HUD of their own
  (dot, prompt, health, held item).
- **Controllers.** The controller that presses Start becomes player 2's. Player 1 keeps keyboard and
  mouse, and if a second controller is connected it is player 1's (they can switch between it and
  the keyboard freely). With two controllers, player 1 should move or press something on theirs
  before player 2 presses Start, so the mod can tell them apart; Start on player 1's own controller
  still just pauses.
- While a menu is open, player 2's controller can still move the menu selection.
- The game only draws and lights the rooms around player 1. While player 2 is in, the rooms (and
  floor) around player 2 are added, so each player sees their own surroundings without the whole
  dungeon being drawn.

## Build from source

```
dotnet build SplitScreen.csproj -c Release \
  -p:GameManaged="<MIMESIS>/MIMESIS_Data/Managed" \
  -p:MelonDir="<MIMESIS>/MelonLoader/net35"
```

`looks/` holds the add-on; build it the same way from that folder, adding
`-p:SplitScreenDll=<path to SplitScreen.dll>`.

The join handshake follows the approach of DooDesch's MIT-licensed FakePlayers mod.

## Other mods

- **MimesisTweaks** switches off lamps far from player 1 ("Disable distant lamps"). This mod keeps the
  lamps around player 2 on while you play split screen, so both can be used together.

## Player 2's microphone

- One microphone: it is player 1's. Player 2 has no voice of their own (they still hear everything).
- Two microphones: player 2 speaks through the second one as themselves, and the other players hear
  that voice coming from player 2's body. Nothing extra is played on your own PC.
- This works when you host, and when you join someone else's lobby **if the host also has this mod**
  (the voice server runs on the host's PC, and the host's copy of the mod adds the extra speaker).
- Pick the microphone with `Player2Microphone` in `UserData/MelonPreferences.cfg` (part of its name),
  leave it empty for automatic, or set it to `off`.

## Building from source

The game's own files are not in this repository. Point the build at them:

```
dotnet build -c Release SplitScreen.csproj -p:GameManaged="<MIMESIS>/MIMESIS_Data/Managed" -p:MelonDir="<MelonLoader>/net35"
cd looks
dotnet build -c Release -p:GameManaged="<MIMESIS>/MIMESIS_Data/Managed" -p:MelonDir="<MelonLoader>/net35" -p:SplitScreenDll="<path to the SplitScreen.dll just built>"
```

`src/` is the main mod (`SplitScreen.dll`); `looks/` is the add-on that lets player 2 use Mimesis Color
Customization (`SplitScreenLooks.dll`, built against `lib/MimesisColorCustomization.dll`).

## Releases

The packaged mod for the current version lives in `release/`. Pushing a commit to `main` that raises
`version_number` in `manifest.json` (with the matching zip in `release/`) publishes it automatically:

- to this repository's Releases tab;
- to Thunderstore (`Lordfulger/SplitScreen` in the MIMESIS community), if the repository secret
  `THUNDERSTORE_TOKEN` holds a Thunderstore service-account token for the `Lordfulger` team.
