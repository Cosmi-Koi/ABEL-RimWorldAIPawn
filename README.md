<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/abel-logo-dark.svg">
    <img src="assets/abel-logo-light.svg" alt="ABEL" width="360">
  </picture>
</p>

# AI Pawn (Local LLM) — starring Abel

A RimWorld 1.7 mod where a **local language model lives the life of one pawn**.
She decides what to do, talks to people, keeps a memory and a diary, and says short lines above her head.
Not a chat window, not a narrator: the model runs her day, and the mod gives her the reflexes a small model is too slow for.

<!-- picture of Abel goes here: About/Preview.png -->

## Meet Abel

Abel is the pawn this mod was built with: early twenties, bold, a smartass who gives everyone nicknames,
secretly soft on animals. She lives in a bombed-out city with her lover Douglas "Shorty" Erickson,
who keeps getting hurt. Some of her lines, straight from her log:

> *"Too slow!"* — while shooting a raider who charged her
>
> *"Get up, mate — you need that wound looked at."* — to Douglas, again
>
> *"Damn, this smoke is killing me."* — fighting a house fire
>
> *"Miserable weather for anything fun at all."* — every rainy day

Her personality is `personality.txt`. Rewrite it and your pawn becomes someone else.

## What she does

- **Decides** (every couple of in-game hours and on events): 30+ actions such as work, eat, rest, fight, flee, cook,
  hunt, build, trade, craft, research, loot, relax, chat, follow, go_to, explore.
- **Sees**: her health, enemies, weather and temperature, home, fire and smoke, food, money, her workbenches,
  fun things, climate devices and power, her lover's state (hurt, high, overdosed, asleep).
- **Remembers**: last actions, her goal, a note about each person, a rolling 7-day diary. Saved in the save file.
- **Fights with sense**: keeps distance by gun type (shotgun, pistol/SMG, rifle, machine gun, sniper),
  stands and shoots at chargers, never shoots through friends, stays away from flamethrowers,
  fights animals from range when armed and healthy, runs when she can't.
- **Builds a home**: hut, campfire, lamp, defenses, storeroom, freezer, generator, traps, turret, fun things.
  Furniture goes indoors. Storage crates that accept nothing get opened up.
- **Fights fires**: clears plants around buildings, calls the neighbours to help.
- **Loves someone**: bring a character saved with *EdB Prepare Carefully* in as her lover.
  She carries him to bed when he's down (checking which way has less smoke), tends him, chats with him,
  and knows withdrawal and overdose only pass with time. He drafts and fights beside her.
- **Trades**: sells spare loot, buys medicine, food and ammo for her own gun (never sells ammo or medicine).
- **Listens to you**: select her and press *Tell ...* to type what you want (any language). She answers and does it her way,
  unless it would get her killed. The request stays with her for a few in-game hours.
- **Follows the Schedule tab**: sleep hours, she goes to bed when tired (and is left asleep); work hours, no lying around
  or wandering off; recreation hours, fun before chores. Danger, hunger, wounds and your *Tell* requests still come first.
  Can be turned off in the settings.
- **Downed enemies**: once the fight is over she decides herself whether to finish them off or patch them up.
  Strangers' bodies go to a corpse dump away from home, or into the crematorium.
- **Furnishes her home**: a table with a seat, a shelf, an end table and a dresser by the bed; the pantry stays out of the bedroom.
- **Resources and power**: digs the ore she is short of (steel, components) on her own land, cuts stone into blocks,
  and lays power cables to anything that has no power. Once researched she adds solar panels and batteries.
  A plan you cancel is left alone for two days.
- **Makes her own ammo** (Combat Extended): when rounds for her gun run low and she knows Gunsmithing,
  she sets up a loading bench and keeps a stock.
- **Survives bad answers**: when the model runs out of tokens mid-thought, the decision is rescued from its reasoning.
  If the server is down, she simply behaves like a normal colonist until it's back.

## Requirements

- **RimWorld 1.7**
- **[Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077)**
- **A local model server**: [LM Studio](https://lmstudio.ai) or [Ollama](https://ollama.com), with a 9B model (see below).
- Optional, used when present: Combat Extended (ammo, smoke), EdB Prepare Carefully (partner),
  Vanilla Temperature Expanded (AC), RimCities (respects the towns' land). Everything else falls back to vanilla.
- **[Mods that work with it](COMPATIBILITY.md)**: the 125 mods Abel's game runs with, with Workshop links.

### Graphics card (VRAM)

|  | VRAM | Model | Context |
|---|---|---|---|
| **Recommended** | 8 GB | 9B at **Q4_K_M** | 8192 |
| **Minimum** | 6 GB | 9B at about **3.5 bits** (IQ3_M or Q3_K_M) | 6144 |

On 6 GB:

- RimWorld uses the same card, so part of the model may move to the CPU. She still plays, just more slowly
  (answers in about 10–20 seconds instead of 5–7). Food, fights, wounds and fire are handled by the mod's code,
  so slow answers do not put her in danger.
- In LM Studio turn on **Flash Attention** and set the **KV cache to Q8_0**: it halves the memory the context needs.
- At 3.5 bits her voice gets a little flatter and broken answers happen more often (the mod rescues most of them).
- **Smaller than 3.5 bits has not been tried.** It may work, but expect a weaker character and more broken answers.

## Install

1. **Harmony**: subscribe to [Harmony on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077).
2. **Download the mod**: open the [latest release](https://github.com/Cosmi-Koi/ABEL-RimWorldAIPawn/releases/latest)
   and download the `.zip` under *Assets* (the green **Code** button > **Download ZIP** works too).
   The mod is ready to play: the built `1.7/Assemblies/AIPawn.dll` is inside, nothing to compile.
3. **Unzip it into RimWorld's `Mods` folder.** On Steam: right-click RimWorld > *Manage* > *Browse local files*,
   then open `Mods` (make the folder if it is missing).
   - The folder will be called something like `ABEL-RimWorldAIPawn-main`. The name does not matter.
   - Check that the `About` folder sits **directly** inside it: `Mods/ABEL-RimWorldAIPawn-main/About/About.xml`.
     If you see `ABEL-RimWorldAIPawn-main/ABEL-RimWorldAIPawn-main/About`, move the inner folder up one level.
4. **Turn it on**: start RimWorld > *Mods*, enable **AI Pawn (Local LLM)** and put it **below Harmony**
   (with many mods, putting it last is safest). Restart the game when asked.

**Updating**: download the ZIP again and replace the folder. Keep a copy of your own `personality.txt`
(and `keep_items.txt` or `bring_partner.txt` if you use them) and put them back afterwards.

## Setup

1. **LM Studio**: download a 9B chat model (GGUF, Q4_K_M; see the graphics card table above), load it with
   context length 8192, start the server (`http://localhost:1234`).
   **Ollama**: `ollama pull qwen3.5:9b`, keep Ollama running, press *Preset: Ollama* in the settings.
2. Options > Mod settings > AI Pawn: pick the preset, *Find models*, pick one, *Test connection*.
3. Start a one-pawn scenario. The mod picks the colonist (or choose one in the settings).
4. Edit `personality.txt` any time; it is re-read on every decision.

### Make your own character

Abel is only the example. To play your own:

1. **Make the colonist** in RimWorld (any scenario, or with Prepare Carefully). Name, gender and age come from the game.
2. **Pick them**: with the save loaded, Options > Mod settings > AI Pawn, or let the mod take the first colonist.
3. **Write who they are, inside the game**: Options > Mod settings > AI Pawn > **4) Character**.
   Press *Start from the blank template*, fill it in, press **Save as my character**. No files to edit.
   - It is saved outside the mod folder, so **updating the mod never wipes it**.
   - *Go back to Abel* switches back any time and keeps a backup of yours.
4. Tips:
   - **Example lines matter most**: the model copies their tone and length.
   - Up to 8000 characters are read; shorter is better for small models.
   - English works best with small models. *Load Abel in Thai* shows a Thai example.
   - Set **Speech language** in the settings to the language she should speak.
   - Changes count from the next decision, no restart needed.
5. Your character is yours: the character license covers only Abel.

Prefer files? The editor writes to `RimWorld by Ludeon Studios/AIPawn/personality.txt` (next to the speech log).
Without that file, the mod's own `personality.txt` (Abel) is used.

### Bring in a partner (optional)

1. Save a character in *Prepare Carefully* (it lands in `RimWorld by Ludeon Studios/PrepareCarefully/<name>.pcc`).
2. Write the name (without `.pcc`) into `bring_partner.txt` in the mod folder.
3. Load the save: your character arrives near her home as her lover, and the file is renamed to `bring_partner.done.txt`.
   Any gender works: the partner keeps the gender from the `.pcc` file. Make sure your pawn's sexuality fits
   (for example the *Bisexual* or *Gay* trait), or the game itself may not keep them together happily.

### Reading her mind

Everything she thinks, says and does goes to
`%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\AIPawn\speech_log.txt`.
Tags such as `[combat]`, `[partner]`, `[fire]`, `[tools]`, `[power]`, `[research]` show what the reflexes did.

## Building

```
cd Source
dotnet build -c Release
```

Needs the .NET 10 SDK. The DLL goes to `1.7/Assemblies/AIPawn.dll`.
The project expects the mod at `<RimWorld>/Mods/RimWorldAIPawn` and Harmony from the Steam Workshop.
Anywhere else:

```
dotnet build -c Release -p:RimWorldDir="D:/Games/RimWorld/" -p:HarmonyDll="D:/path/to/0Harmony.dll"
```

## Honest limits

- A 9B model is clever about people and feelings, weak on facts (it will invent gun trivia). The code handles
  anything that must be right and fast; the model handles character and the bigger choices.
- Built and played on one heavily modded game (about 120 mods), and run on a plain game (Harmony + Core only) without errors.
  Newer features (the "Tell her..." button, furniture, zones, mercy for downed enemies, solar and batteries,
  ammo making, the schedule) have only been played briefly.

## License

- **Code**: [MIT](LICENSE). Use it, change it, share it; keep the credit.
- **Abel** (her personality files, story and voice): [CC BY-NC-SA 4.0](CHARACTER_LICENSE.md).
  Credit Cosmi-Koi, **no commercial use**, and share your version the same way.
- RimWorld and the other mods named here belong to their own creators.

Author: Cosmi-Koi

Built with [Claude Code](https://claude.com/claude-code): Cosmi-Koi created Abel, decided what she should do,
played and tested every feature and found the bugs; the code was written together with Claude.
