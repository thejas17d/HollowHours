# Hollow Hours

Mobile (Android) 2–6 player co-op survival game set in an emptied, rain-soaked Tokyo.
Design: [`docs/GAME_DESIGN.md`](docs/GAME_DESIGN.md). Current milestone: **M0.5 City Test**, one alley as an art go/no-go.

## Layout
| Path | What |
|---|---|
| `docs/` | Design document |
| `tools/fetch_assets.py` | Downloads free CC0 textures/HDRIs (Poly Haven) and OFL Japanese fonts (Google Fonts) into `art/` |
| `tools/gen_signs.py` | Generates the Japanese sign/lantern/noren/poster atlas, skyline windows and puddle masks into `art/generated/` |
| `tools/materials.json` | Every material in one place (used by Blender preview and the Unity builder) |
| `tools/blender/build_alley.py` | Procedural Tokyo back alley. Exports `art/export/Alley01.fbx` + light markers, renders previews |
| `tools/pack_unity_textures.py` | Packs textures (mask maps), atlases, model and FX sprites into the Unity project |
| `Unity/Assets/HollowHours/Scripts/` | C#: `Editor/CityTestBuilder.cs` (scene build, bake, screenshots, APK), `Runtime/` (touch controller, rain follow, FPS HUD) |
| `Unity/` | Unity 6 LTS (URP) project |
| `art/` | Downloaded and generated art (git-ignored, all regenerable with the tools above) |

Not in git (regenerable): `art/`, `Unity/Assets/HollowHours/Art/` (filled by `pack_unity_textures.py`), baked lightmaps, `Builds/`.
After a fresh clone, run the rebuild steps below before opening the scene.

## Downloads
APK builds are attached to [Releases](https://github.com/thejas17d/HollowHours/releases).

## Rebuild everything
Requires Unity 6000.6.12f1 with Android Build Support, Blender 4.5 LTS, Python 3 with Pillow and NumPy.
```
python -I tools/fetch_assets.py
python -I tools/gen_signs.py
"C:/Program Files/Blender Foundation/Blender 4.5/blender.exe" -b --python tools/blender/build_alley.py -- --export --render art/renders/{cam}.png --cam street,high
python -I tools/pack_unity_textures.py Unity
Unity.exe -batchmode -projectPath Unity -executeMethod HollowHours.EditorTools.CityTestBuilder.BuildBakeShoot -quit -logFile -
Unity.exe -batchmode -buildTarget Android -projectPath Unity -executeMethod HollowHours.EditorTools.CityTestBuilder.BuildAndroid -quit -logFile -
```
In the editor the same steps are under the **Hollow Hours** menu.

## Licences of third-party content
- Textures and HDRIs: Poly Haven, CC0
- Fonts: Noto Sans/Serif JP, Dela Gothic One, Yuji Syuku, Reggae One, RocknRoll One, Kaisei Decol: SIL Open Font License
- All shop names and signs are fictional.
