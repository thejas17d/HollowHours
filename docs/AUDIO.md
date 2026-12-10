# Hollow Hours — Audio (owner: audio)

The design says realism comes mostly from lighting, rain and sound. This is the audio layer: one self-starting
director, a mixer, scene ambience profiles, footsteps by surface, UI sounds, gameplay stingers and voiced lines.
**Nothing in other owners' files is edited.** Everything attaches itself at runtime through public events, scene
names and component lookups.

## Rebuild
```
python -I tools/audio/synth_audio.py      # ~2 min, numpy only -> art/generated/audio + Unity Art/Audio (git-ignored)
python -I tools/audio/voice_fx.py         # PA / loudspeaker / speaking-tube processing -> Unity Audio/Voice (tracked)
python -I tools/audio/check_audio.py      # numeric listening checks (seams, clipping, DC, late starts) -> exit 1 on failure
python -I tools/audio/preview_mix.py      # listenable scene previews -> art/renders/audio/preview_*.wav
HH_WHO=audio python -I tools/with_lock.py unity -- "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Unity.exe" \
   -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.AudioBuilder.BuildAndCheck -logFile logs/audio.log
```
- `AudioBuilder.BuildAll()` does the following:
  - re-imports the clips with mobile settings;
  - creates `Audio/HH_Mixer.mixer` if it is missing or incomplete;
  - builds the clip banks, the ambience profiles (`Data/Audio/Profiles/Amb_*.asset`) and the voice lines;
  - writes the library `Audio/Resources/HH_Audio.asset`.
- `AudioBuilder.Check()` checks that every clip imports with its rule, every referenced bank exists, every scene has a
  profile, and every voice line has a clip. It writes `logs/audio_check.txt` and exits 1 on failure.
- Profiles are defined in code (`AudioBuilder.BuildProfiles`) and rebuilt on every run, so edit them there, not in
  the assets.

Voices (only when ≥ 4 GB RAM is free and no Unity bake is running; see the docstring for the venv setup):
```
T=C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/audio/tts
$T/venv314/Scripts/python -X utf8 -I tools/audio/tts_voices.py --kokoro-dir $T/dl_kokoro --no-alts [--only clerk_00,...]
python -I tools/audio/voice_fx.py
```

## Runtime (`Scripts/Runtime/Audio/`, namespace `HollowHours.Audio`)
| Piece | What it does |
|---|---|
| `AudioDirector` | Creates itself after the first scene loads (`RuntimeInitializeOnLoadMethod`, DontDestroyOnLoad). It skips headless batch runs. It loads `Resources/HH_Audio`, applies bus volumes, picks the profile from the loaded scene names (active scene first, then priority), keeps a pool of 20 one-shot voices, finds the `AudioListener`, and every 2 s routes other owners' AudioSources that have no mixer group (train, trial props) into **SFX**. Every 1 s it adds `FootstepAudio` to each `PlayerMotor`. |
| `AmbiencePlayer` | Handles four kinds of layer: **beds** (2D stereo loops cross-faded by sky exposure), **scatters** (random one-shots around the listener), **emitters** and **walls** (gutter streams). Exposure comes from 9 raycasts (up, 40° and 70° from vertical), 3 per frame. Emitters are loops attached to scene lights or objects at load: for example vending machines by their light colour (0.85, 0.93, 1.0), neon by saturated light colour, fluorescent tubes by white light, or objects named "vending". Only the nearest *n* per rule play; a pooled source fades out, jumps and fades back in. Walls hug the wall base left and right of the listener. |
| `FootstepAudio` | Subscribes to `PlayerMotor.Footstep/Landed/Jumped` and `Interactor.Interacted`. It plays surface footsteps (soft below intensity 0.62, hard above or on landing), cloth on every step when running and every other step when walking, landings, jumps, crouch rustle, and crawl when Downed. Remote players get landings and jumps from `Grounded` changes. Your own steps are mostly centred (spatial 0.25 in FPP, 0.6 in TPP, no attenuation inside 4.5 m); other players' steps are fully 3D. |
| `SurfaceResolver` | Checks, in order: the collider's physics-material name, object and parent names, tag, the material of single-material renderers, then the profile's `defaultSurface`. Two position rules follow. Wet asphalt becomes a puddle where a fixed noise field says so (`puddleAmount`), so the same spot always splashes. Concrete under open sky counts as wet (`wetWhenExposed`, used for the car park edges and roof). |
| `VoicePlayer` | Hooks `Subtitles.Line`. If the Japanese text matches a library line (ignoring spaces, punctuation and full- vs half-width), it plays the clip on the **Voice** bus after the line's delay. A newer line replaces an older one. |
| `GameplayAudio` | Reacts to `PlayerVitals.AnyStateChanged`. For your own player: downed sting, a heartbeat that speeds up as bleed-out runs down, world muffling (low-pass), revive and death stings. For other players: a 3D "ally down" sting. It polls `TrialController.Active.State` for start/clear/fail stings and `Grace.Days` reaching 0 for the red-light sting. |
| `UISounds` | Every 1.5 s, and whenever the pause menu toggles, it adds listeners to every uGUI `Button`/`Toggle`/`Slider`/`TMP_Dropdown`. A button's name or label picks back, confirm or tap. Sliders tick with pitch set by the value, so the master-volume slider makes a sound at its new level. Also plays the pause-menu open/close. |
| `AudioPrefs` | Per-bus volumes in PlayerPrefs (`hh.vol.music/sfx/amb/voice/ui`). Master stays `GameSettings.MasterVolume`. |

**API for other owners** (all static, null-safe, no-ops when audio isn't running):
- `AudioDirector.Play("bank", position, volume)` and `Play2D("bank", volume, pan, pitch)`.
- `AudioDirector.Footstep(position, intensity, surface = null, ground = null)`: for walkers that aren't a PlayerMotor, e.g. the Car Park hunter.
- `AudioDirector.Exists("bank")`.
- Useful banks: `cp_scrape_far` (the distant metallic scrape in the Car Park intro), `vending_clunk`, `clank_far`, `st_*`.

## Mixer `Audio/HH_Mixer.mixer`
`Master` has the child groups `Music`, `SFX`, `Ambience`, `Voice`, `UI` and `Reverb`.
- **Voice** sends to a *Duck Volume* on **Ambience** and on **Music**: threshold −38 dB, ratio 400 %, attack 60 ms, release 600 ms.
- **SFX** and **Ambience** each have a *Lowpass Simple* effect (`SFXCutoff`/`AmbCutoff`) used to muffle the world while you are downed, dead or spectating.
- **SFX** sends post-fader (`ReverbSend`) to **Reverb**, which has an *SFX Reverb* effect (`ReverbDecay`, `ReverbRoom`). Each scene profile sets these: alley 0.9 s, train 0.45 s, car park 2.3 s with a strong send, ledger 0.5 s.
- Exposed parameters: `MasterVol MusicVol SFXVol AmbienceVol VoiceVol UIVol SFXCutoff AmbCutoff ReverbSend ReverbDecay ReverbRoom`.

Unity has no public API for building a mixer, so the builder uses `UnityEditor.Audio` internals through reflection. If a future Unity breaks that, the builder logs an error and the director still works: it applies the bus volumes and voice ducking in code. You lose the reverb and the low-pass.

## Scene profiles (`Data/Audio/Profiles/Amb_*.asset`)
Each profile matches scenes by case-insensitive name prefix.

| Profile | Scenes | Content |
|---|---|---|
| Alley | `CityTest*`, `Alley*`, `District*`, `Street*` | **Beds:** open rain, covered rain, awning drumming (when under a low roof), city hum, wind. **Scatters:** drips (puddle, metal, concrete), near splashes when covered, gusts, a far siren every 80–200 s, far clanks, crows, a wind-rattled shutter, an empty can rolling. **Emitters:** vending hum + compressor clunk, neon buzz. **Walls:** gutter streams. **Steps:** wet asphalt with puddles. |
| Title | `Title` (the alley loads additively behind it) | Softer alley rain and city, vending/neon emitters, title music (dark drone + sparse bells in the *miyako-bushi* scale). |
| LastTrain | `LastTrain*` | TrainAudio (train owner) keeps rumble, wind, roof rain and events. Here only: hand straps knocking, train-floor steps, small-car reverb. |
| CarPark | `CarPark*` | Concrete room tone, far rain under the decks, open rain and wind at the edges, echoing drips, structure creaks, far sirens, fluorescent hum, exit-sign buzz. Steps: concrete, wet or puddled under open sky. Long concrete reverb. |
| Vending | `Vending*` | Street rain (open, covered, awning), objects named "vending" hum, neon, crows, sirens. |
| Ledger | `Ledger*` | Warm back office: rain heard from inside, faint city, fluorescent hum, wood steps (tatami where named), small-room reverb. |
| Dev / Default | `Dev_*` / anything else | Far rain + city hum. |

## Content (all original, synthesised, CC0) — `tools/audio/synth_audio.py`
- **Synthesis methods:**
  - water: Minnaert-style bubble "plinks", rising-pitch decaying sines;
  - hard surfaces: noise ticks and modal resonators;
  - rain beds: tens of thousands of droplet events scattered on a circular time line over shaped noise;
  - spaces: convolution with synthetic impulse responses;
  - loops: built circularly (noise shaped over exactly one period, events and reverb tails wrap, tones complete whole cycles).
- **Beds (stereo):**
  - rain: open (24 s), covered (24 s), awning (16 s), far (24 s);
  - wind (30 s), city hum (30 s; the 100 Hz transformer hum is right for 50 Hz east-Japan mains);
  - car-park room tone (20 s).
- **Emitters (mono loops):**
  - neon buzz (100 Hz with gas "frizz" and crackle), fluorescent hum;
  - vending machine (compressor, fan, transformer, rattles) + 2 compressor clunks;
  - outdoor air-con unit (made, not placed yet);
  - gutter stream, downpipe.
- **Ambient one-shots:**
  - drips: 8 puddle, 5 metal, 5 concrete, 5 car-park; 6 near splashes;
  - 4 wind gusts;
  - 3 far sirens (Japanese ambulance two-tone 960/770 Hz, electronic wail, motor siren), each with doppler drift and city echo;
  - 5 crow series (large-billed crow);
  - 3 far clanks, 2 shutter rattles, 2 rolling cans;
  - 3 car-park creaks, 2 far metal scrapes;
  - 3 train strap knocks.
- **Foley:**
  - footsteps on 7 surfaces (asphalt, puddle, concrete, metal, train, wood, tatami) × soft/hard × 8 variations;
  - 8 cloth, 4 jump, 4 land, 6 crawl.
- **UI:** tap, toggle, slider tick, confirm (two soft tones a fifth apart), back, open, close, hold-done.
- **Stingers:** trial start, downed, revive, ally down, death, Grace red light, trial clear (bittersweet bells), trial fail, heartbeat.
- **Music:** title drone (64 s loop).
- **Loop-owner hooks** (`Art/Audio/Resources/Audio/Loop/`, picked up by `HollowHours.Loop.LoopAudio`): lantern_lit, dawn (swell + waking sparrows + a crow), redlight_drone (seamless), redlight_death, vote.

**Import settings** (`Scripts/Editor/Audio/AudioImportRules.cs`; set as the default and as an Android override):

| Category | Format | Load type | Other |
|---|---|---|---|
| Beds | Vorbis q0.5 | compressed in memory | stereo |
| Music | Vorbis q0.45 | streaming | |
| Sirens | Vorbis q0.4 | streaming | mono, 32 kHz |
| Other one-shots | Vorbis q0.5 | compressed in memory | mono |
| Emitters and foley | ADPCM | compressed in memory | mono; cheap decode for many voices |
| UI | ADPCM | decompress on load | lowest latency |
| Stingers | Vorbis q0.55 | | |
| Voice | Vorbis q0.6 | | mono, 22 kHz |

## Voices
- **Engine:** Kokoro-82M (hexgrad, Apache-2.0), ONNX build from kokoro-onnx (MIT), Japanese G2P with misaki/pyopenjtalk. No PyTorch; 615 MB peak RAM.

| Role | Voice | Speed |
|---|---|---|
| pa (train announcements) | `jf_alpha` | 0.92 |
| alarm | `jf_tebukuro` | 1.08 |
| speaker (car park) and clerk (Ledger's 番頭) | `jm_kumo`, the only Japanese male Kokoro voice | 0.85 / 0.8 |

- **Processing** (`tools/audio/voice_fx.py`):
  - **PA:** band-limited ceiling speakers (280 Hz–5.2 kHz with a presence lift), light drive, 3 speakers at 0/11/23/37 ms, small-car reverb, hiss and mains hum, on/off clicks. The game starts it 1.45 s after the subtitle, so it follows the train's 2.4 s chime.
  - **Alarm:** harder band, more drive.
  - **Car-park loudspeaker:** a 350 Hz–3.4 kHz horn, heavy drive, crackle and dropouts, a power-on thump, hum, 2.3 s concrete reverb, a 190 ms slap-back from a far horn.
  - **Clerk:** brass speaking-tube resonances, hollow band, small warm room, lid click.
- **Lines** (`tools/audio/voice_lines.json`, 30 total):
  - Last Train PA ×8 and alarms ×2 (11 clips are generated);
  - Car Park speaker ×8 and Ledger clerk ×12. Their text is already mapped, but their audio is **not generated yet**, because the machine had < 4 GB free. Run the two commands above, then `AudioBuilder.BuildAll`.
- **Not voiced:** dynamic lines (Ledger NPC chat, numbers inside sentences) and the survivor's own thought 「また停電だ。」.
- **Licence:**
  - Kokoro is Apache-2.0.
  - jf_tebukuro and jm_kumo were trained on the koniwa corpus, read by TNC (テレビ西日本) announcers, licensed CC BY 3.0. Whether TTS output counts as a derivative of that audio is unclear, so we credit it to be safe (see CREDITS).
  - jf_alpha's training source is undisclosed.
- **VOICEVOX:** probably more natural pitch accent, and its terms allow commercial use with a credit (e.g. 冥鳴ひまり, 九州そら, 玄野武宏). Its downloader asks the user to accept those terms interactively, so the user has to accept and run it. Not used yet.
- **Rejected:** Coqui XTTS (non-commercial licence), Windows voices (Microsoft terms), VOICEVOX No.7 and 青山龍星 (need prior approval for commercial use).

## What was checked, and how
- **`check_audio.py`, every clip:** finite samples, no clipping, DC offset < 0.01, not silent, starts on time.
- **Every loop:** the jump across the wrap point is below the 99.5th-percentile step inside the loop (all ≤ 0.7×), and the spectral flux across the seam is within the loop's own 95th percentile (all ≤ 0.95×). So no click and no timbre jump at the seam.
- **Spectral sanity:** rain centroid ~3.9 kHz; covered rain ~0.8 kHz; asphalt steps 1.5–2.4 kHz; metal ~1.2 kHz.
- **Phone speakers:** train and wood steps were first measured with 90 % of their energy under 250 Hz, which a phone speaker can't play. They were rebalanced so each step has a 0.5–6 kHz click.
- **Mix balance:** measured in the previews in the 400 Hz–6 kHz band. In the alley, steps were ~6 dB over the rain, so the alley rain was turned down and your own steps were given no distance attenuation.
- **Limit:** nobody has listened to these on real headphones or a phone yet. Synthesised footsteps and crows are the weakest parts.

## Cost on the phone (estimate)
- **Memory:** about 9 MB resident for the whole library: beds ≈ 2.6 MB, music streamed ≈ 1 MB, foley ≈ 1 MB, the rest small. Everything referenced by `Resources/HH_Audio` loads with it.
- **Voices at once:**
  - in the alley: about 5 beds + up to 5 emitters + 2 walls + about 3–6 one-shots;
  - Last Train: TrainAudio's ~13 + a few of ours, inside Unity's 32 real voices;
  - beds are priority 40, footsteps 90–120, emitters 160, ambient one-shots 170, so ambience gives way first.
- **CPU:**
  - 3 raycasts per frame, plus 2 every 0.3 s for walls and 1 per footstep;
  - emitter re-assignment every 0.25 s;
  - one `FindObjectsByType<AudioSource>` every 2 s, `PlayerMotor` every 1 s, `Selectable` every 1.5 s;
  - Vorbis decoding for about 6 streams;
  - mixer effects: 2 low-pass, 2 duck, 1 SFX Reverb. The reverb is the most expensive, and there is one instance.

## Still needs real recordings (quality gaps)
- **Footsteps:** above all wet asphalt and puddles, which are synthetic and convincing only up to a point. Record a phone in a quiet place: sneakers and leather shoes on wet asphalt, a puddle, concrete, metal stairs, a train floor, tatami.
- **Rain:** rain on a fabric awning and on corrugated metal.
- **Crows:** ハシブトガラス, at dawn.
- **City:** a real Tokyo night room-tone, with the traffic removed.
- **Voices:** real human readings for the PA, the car-park speaker and the Clerk (GAME_DESIGN §8: friends recording on a phone).
- **Car Park:** a real car alarm (Car Park needs alarms; this library has none yet).
