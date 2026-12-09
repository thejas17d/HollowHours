# Hollow Hours

Mobile (Android) 2–6 player co-op survival game set in an emptied, rain-soaked Tokyo.
Current milestone: **M1+M2 — first playable**: title/lobby, Solo / LAN / room-code sessions, four survivors,
third-person and first-person play with phone controls, the Shibuya back alley (free roam) and the first trial, **Last Train**.

## Docs
| File | What |
|---|---|
| [`docs/GAME_DESIGN.md`](docs/GAME_DESIGN.md) | The game: story, ~34 trials, the Census finale, roadmap |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | Code structure, ownership, APIs, animator/scene contracts, machine rules |
| [`docs/trials/LAST_TRAIN.md`](docs/trials/LAST_TRAIN.md) | Last Train trial spec (markers, flow, numbers) |
| [`docs/NET.md`](docs/NET.md) | Sessions, lobby, vitals/revive/Shade, smoke tests, enabling online room codes |
| [`docs/SHADERS.md`](docs/SHADERS.md) | WetLit / WetReflection / decal / light-cone shaders |
| [`docs/CREDITS.md`](docs/CREDITS.md) | Every third-party asset and its licence |

## Layout
| Path | What |
|---|---|
| `tools/` | Asset pipeline (Python + Blender): alley (`blender/build_alley.py`), train + world (`blender/build_train.py`, `train_world.py`, `train_audio.py`), characters (`character/`), UI fonts (`player/`), `cs_check.py` (C# compile check without Unity), `with_lock.py` (one Unity/Blender at a time), `net_smoke.py` (2-instance multiplayer test) |
| `Unity/Assets/HollowHours/Scripts/Runtime/` | `Core` (interfaces, settings, subtitles), `Player` (motor, TPP/FPP camera rig, input, interaction), `Character`, `Net`, `Game` (vitals, Grace, HUD, save), `Trials`, `World` (train world), `UI`, `Rendering` |
| `Unity/Assets/HollowHours/Scripts/Editor/` | Builders: `BuildAll.cs` (whole pipeline + APK), `CityTestBuilder`, `LastTrainBuilder`, `Character/`, `Player/` (+ PlayMode tests), `Net/` |
| `Unity/Assets/HollowHours/Shaders/` | Custom URP shaders (wet surfaces, train, characters) |
| `art/` | Downloaded and generated art (git-ignored, regenerable) |

Not in git (regenerable): `art/`, `Unity/Assets/HollowHours/Art/`, baked lightmaps (`Scenes/*/`), `Builds/`, `logs/`.

## Downloads
APK builds are attached to [Releases](https://github.com/thejas17d/HollowHours/releases).

## Rebuild everything
Requires Unity 6000.6.12f1 with Android Build Support, Blender 4.5 LTS, Python 3 with Pillow, NumPy and fontTools.
Run Unity/Blender through `python -I tools/with_lock.py unity|blender -- <command>` on low-memory machines.
```
# art sources
python -I tools/fetch_assets.py
python -I tools/gen_signs.py
blender -b --python tools/blender/build_alley.py -- --export
python -I tools/pack_unity_textures.py Unity
python -I tools/blender/train_textures.py
blender -b --python tools/blender/build_train.py -- --export
python -I tools/blender/train_textures.py
blender -b --python tools/blender/train_world.py -- --export
python -I tools/blender/train_audio.py
python -I tools/blender/train_pack.py
python -I tools/character/fetch_character_assets.py
python -I tools/character/setup_mpfb.py
python -I tools/character/blender_char.py tools/blender/character/build_survivors.py
python -I tools/character/prep_mocap.py
python -I tools/character/blender_char.py tools/blender/character/convert_anims.py
python -I tools/character/pack_unity_character.py
# Unity: every builder in order (alley, train, characters, player, net), full bakes, then the APK
HH_BAKE_QUALITY=full Unity.exe -batchmode -quit -buildTarget Android -projectPath Unity -executeMethod HollowHours.EditorTools.BuildAll.RunAndAndroid -logFile -
```
Character portraits lit by the alley come from `CharacterBuilder.BuildAndShoot` (run it once after `BuildAll`).
In the editor the same steps are under the **Hollow Hours** menu.

## Tests
- `python -I tools/cs_check.py` — compiles all C# (editor, and Android player without UnityEditor) in ~10 s.
- Player PlayMode suite: `Unity.exe -batchmode -projectPath Unity -runTests -testPlatform EditMode -testFilter HollowHours.EditorTools.PlayerPlayModeTests -testResults results.xml`
- Multiplayer smoke: `NetBuilder.BuildWindowsSmoke`, then `python -I tools/net_smoke.py full|death|solo`.

## Licences of third-party content
See [`docs/CREDITS.md`](docs/CREDITS.md). All brands, shops, signs and the train line are fictional.
