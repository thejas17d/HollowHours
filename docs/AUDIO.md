# Hollow Hours — Audio (owner: audio)

The design says realism comes mostly from lighting, rain and sound. This is the audio layer: one self-starting
director, a mixer, scene ambience profiles, footsteps by surface, the hunter, an adaptive score, UI sounds, stingers,
story cues and voiced lines. **Nothing in other owners' files is edited.** Everything attaches itself at runtime
through public events, scene names and component lookups.

## Rebuild
```
python -I tools/audio/synth_audio.py      # ~2 min, numpy -> art/generated/audio (the synthetic base library)
PY=C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/audio/venv_dsp/Scripts/python     # numpy + soundfile + py7zr
$PY -I tools/audio/fetch_audio.py         # once: CC0 recordings -> art/generated/audio_dl/<key>/ (+ SOURCE.txt each)
$PY -I tools/audio/extra_audio.py         # ~4 min, < 800 MB: recorded layers + wave-3 content -> art/generated/audio_rec,
                                          #   then packs both into Unity Art/Audio (git-ignored; audio_rec wins on equal paths)
python -I tools/audio/voice_fx.py         # PA / loudspeaker / broadcast / tube processing -> Unity Audio/Voice (tracked)
python -I tools/audio/check_audio.py [--unity]   # numeric checks + loudness per category -> exit 1 on failure
python -I tools/audio/preview_mix.py [names]     # listenable previews -> art/renders/audio/preview_*.wav
HH_WHO=audio python -I tools/with_lock.py unity -- "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Unity.exe" \
   -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.AudioBuilder.BuildAndCheck -logFile logs/audio.log
```
- `extra_audio.py [groups] [--no-pack]` — groups: `story beds steps crows hunter foley carpark ledger distant ui stingers
  score emitters`. Without groups it runs all. Deterministic (fixed seeds). Writes `audio_rec/manifest.json`
  (length, peak, LUFS per clip).
- `AudioBuilder.BuildAll()`:
  - re-imports the clips with mobile settings (`AudioImportRules`, version 4);
  - creates `Audio/HH_Mixer.mixer` if it is missing or incomplete;
  - builds the clip banks (`name_NN.wav` → bank `name`; `mus_x_loop` is also reachable as `mus_x`), the ambience
    profiles (`Data/Audio/Profiles/Amb_*.asset`) and the voice lines;
  - writes the library `Audio/Resources/HH_Audio.asset`.
- `AudioBuilder.Check()` writes `logs/audio_check.txt` and exits 1 on failure. It checks:
  - every clip imports with its rule (default + Android override);
  - every bank the profiles, the director's `StoryAudio` and the audio runtime code name (string literals are scanned)
    exists;
  - every scene has a profile;
  - the four score stems are sample-locked (same length and rate);
  - voice lines without a clip are listed as `note` (they show their subtitle only);
  - an Android memory estimate (resident vs streamed).
- Profiles are defined in code (`AudioBuilder.BuildProfiles`) and rebuilt on every run, so edit them there.
- **Note for clean clones:** `Art/` is git-ignored, its `.meta` files too, so a fresh clone gets new GUIDs for the
  audio clips. Run the full rebuild above before `AudioBuilder.BuildAll` (the library is rebuilt from paths, so this is
  fine as long as the builder runs after the clips exist).

Voices (only when ≥ 4 GB RAM is free and no Unity bake is running; see the docstring for the venv setup):
```
T=C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/audio/tts
$T/venv314/Scripts/python -X utf8 -I tools/audio/tts_voices.py --kokoro-dir $T/dl_kokoro --no-alts [--only id,id,...]
python -I tools/audio/voice_fx.py [ids]
```

## Runtime (`Scripts/Runtime/Audio/`, namespace `HollowHours.Audio`)
| Piece | What it does |
|---|---|
| `AudioDirector` | Creates itself after the first scene loads (`RuntimeInitializeOnLoadMethod`, DontDestroyOnLoad; skips headless batch runs). Loads `Resources/HH_Audio`, applies bus volumes (`AudioPrefs` × dips) to the mixer only when they change, picks the profile from the loaded scene names, keeps a pool of 20 one-shot voices, finds the `AudioListener`, every 2 s routes other owners' AudioSources with no mixer group into **SFX**, every 1 s adds `FootstepAudio` to each `PlayerMotor` and `HunterAudio` to each `HunterAI`. Pause menu → SFX −4 dB, Ambience −5 dB and a 3.2 kHz low-pass (muffle). Owns the `ScorePlayer` and `TrialAudioHooks`. |
| `AmbiencePlayer` | Beds (2D stereo loops cross-faded by sky exposure), scatters (random one-shots around the listener), emitters (loops attached to lights/objects; fluorescent emitters go silent while the car park's lights are out) and walls (gutter streams). Exposure: 9 raycasts, 3 per frame. |
| `ScorePlayer` | **Adaptive score.** Four sample-locked stems (`mus_tension_bed/pulse/high/chase_loop`, 30 s, 72 bpm, started together with `PlayScheduled`) on the Music bus. One *danger* value drives them: hunters (`HunterAI.All`: replicated `State` + distance to the listener; proximity alone tops at 0.5, Search 0.3–0.55, Suspicious 0.5–0.68, LockOn 0.78, Chase/Strike 0.82–1), trial timers flagged `Readout.Alert` (0.6), story pushes (`PushDanger`), the Grace red light (≥ 0.45), your vitals (downed 0.55–0.7: the heartbeat carries it; dead ≤ 0.3). Rises fast (1.2/s), falls slowly (0.12/s). Stem levels: bed 0.55→1, pulse from 0.22, high from 0.5, chase from 0.8. Plays while a trial runs in a profile with `scoreVolume > 0` (CarPark 0.85, Vending 0.6, Ledger 0.5, LastTrain 0.45), or briefly when a story beat pushes danger. Cinematic mode drops pulse and chase. Stops after 4 s of silence. |
| `HunterAudio` | Added to every `HunterAI`. Turns the AI's placeholder synth off (`placeholderAudio = false`, restored on disable). Breathing behind the visor as a 3D loop at the head (calm when patrolling, hard and fast in Chase/LockOn/Strike), torch hum, armour creaks while moving. `HunterAI.Cue` (raised on all peers): step → heavy boot on the resolved surface + gear rattle; alert → pry-bar scrape; search/lost → exhale; lockon → visor lock-on; chase → bark + scrape; strike → wind-up whoosh 0.18 s later; hit → impact. `HunterVisuals.StrikeImpact` → whoosh tail. |
| `TrialAudioHooks` | `CarParkTrial.AlarmChanged(car, on)`: swaps the car's alarm source to one of four fictional alarm patterns (picked from the car's name, so each car sounds different and the same on every peer), adds the arm chirp, disarm chirps when off. `CarParkTrial.LightsOutChanged` → breaker clunk + fluorescent hums off. `LedgerRoom.Sfx(cue, pos)` → `ledger_<cue>` (bell, drum_click, bolts, vault_open, trap, collect, books_closed, box_open). |
| `FootstepAudio` | `PlayerMotor.Footstep/Landed/LandedInfo/Jumped` + `Interactor.Interacted`. Surface footsteps (soft below intensity 0.62, hard above or on landing), cloth, jumps, landings by `LandInfo.Kind` (Heavy → heavy landing with knee/gear thump; Roll → scuff + slide + cloth), crouch rustle, crawl when Downed. Own steps mostly centred; others fully 3D. |
| `SurfaceResolver` | Physics-material name → object/parent names → tag → material → profile default. Puddles from a fixed noise field; concrete under open sky counts as wet. Surfaces: asphalt, puddle, concrete, metal, train, wood, tatami, **carpet** (names with carpet/rug/zabuton/runner). |
| `VoicePlayer` | Hooks `Subtitles.Line`; if the Japanese text (TMP tags, spaces, punctuation and width ignored) matches a library line, plays it on the **Voice** bus. |
| `GameplayAudio` | Downed/revive/death/ally-down stings, heartbeat, world muffle, trial start/clear/fail, Grace red light; a **body fall** when someone goes down; **"spotted"** sting + danger push when a hunter locks on to or starts chasing *you* (server: its `Target`; clients: within 24 m, in front of its visor ±40°, line of sight), 12 s cooldown. |
| `UISounds` | Auto-hooks every uGUI `Button`/`Toggle`/`Slider`/`TMP_Dropdown`. Kind from name/label (back/confirm/tap), or forced by `[snd:confirm|back|tap|none]` in the name. Static `UISound.Play(UISoundKind)`. |
| `AudioPrefs` | Per-bus volumes in PlayerPrefs (`hh.vol.music/sfx/amb/voice/ui`); ux's settings panel writes them. Master stays `GameSettings.MasterVolume`. |

**API for other owners** (all static, null-safe, no-ops when audio isn't running):
- `AudioDirector.Play("bank", position, volume, min, max)`, `Play2D("bank", volume, pan, pitch)`, `Exists("bank")`.
- `AudioDirector.Sting("st_…", volume)` — 2D on the Music bus, high priority.
- `AudioDirector.MusicOverride("mus_opening", fade, volume)` / `ClearMusicOverride(fade)` — replaces the profile's music.
- `AudioDirector.Duck(seconds, db)` — pulls SFX/Ambience (and half on Music) down under a beat.
- `AudioDirector.SetCinematic(bool)` — quieter ambience, no score pulse/chase.
- `AudioDirector.PushDanger(0..1)` — raises the score's danger; decays by itself (0.08/s).
- `AudioDirector.Foley(kind, pos, intensity, local)` — kind: jump, land, land_heavy, vault, slide, stumble, grab, bodyfall.
- `AudioDirector.Footstep(position, intensity, surface, ground)` — for walkers that aren't a PlayerMotor.
- `UISound.Play(UISoundKind.Tap|Confirm|Back|Open|Close|Toggle|Tick|Error|Reveal|Seal|HoldDone)`.
- Story banks for `StoryAudio`: `story_station`, `story_blackout`, `broadcast_chime_up`, `broadcast_chime_down`,
  `phone_buzz`, `torch_click`; stings `st_story_hit/soft/reveal`, `st_lantern_lit`, `st_hunter_spotted`.

## Mixer `Audio/HH_Mixer.mixer`
`Master` → `Music`, `SFX`, `Ambience`, `Voice`, `UI`, `Reverb`.
- **Master** ends with a *Compressor* (threshold −9 dB, 10/150 ms) as a peak guard for phone speakers.
- **Voice** sends to a *Duck Volume* on **Ambience** and **Music** (threshold −38 dB, ratio 400 %, 60/600 ms).
- **SFX** and **Ambience** have a *Lowpass Simple* (`SFXCutoff`/`AmbCutoff`): downed/dead muffle and the pause muffle.
- **SFX** sends post-fader (`ReverbSend`) to **Reverb** = *Receive* → *SFX Reverb* (`ReverbDecay`, `ReverbRoom`), set per profile. (A send can only target a Receive or a Duck Volume.)
- Exposed: `MasterVol MusicVol SFXVol AmbienceVol VoiceVol UIVol SFXCutoff AmbCutoff ReverbSend ReverbDecay ReverbRoom`.
- Built through `UnityEditor.Audio` internals by reflection (no public API). **Order matters:** groups → effects →
  snapshot values → exposed parameters → send targets last. Once a send is connected, every structural edit makes the
  editor's in-place runtime update fail in FMOD (`audiomixerruntime.cpp line 470 … (37)`); a parameter name that
  doesn't exist (e.g. "Resonance" on Lowpass Simple) yields an empty GUID that poisons the snapshot, and a send aimed
  straight at the SFX Reverb (not a Receive) makes FMOD reject the graph on every load. Both were
  found with `AudioBuilder.MixerProbe` (step-by-step build of a throw-away mixer, `logs/audio_mixer_probe.txt`).
  To rebuild the mixer, delete `Audio/HH_Mixer.mixer` and run `BuildAll`. If that breaks, the director still applies
  bus volumes, ducks and dips in code; only reverb and low-pass are lost.

## Scene profiles (`Data/Audio/Profiles/Amb_*.asset`)
| Profile | Scenes | Content | Score |
|---|---|---|---|
| Alley | `CityTest*`, `Alley*`, `District*`, `Street*` | **Beds:** recorded open rain + synthetic near drops, covered rain, awning drumming, city hum with far traffic, recorded wind. **Scatters:** drips, near splashes, gusts, far sirens (80–200 s), far clanks, a **far train on a viaduct** (110–260 s), a **helicopter over the rooftops** (300–620 s, open sky only), dawn crows (rarer: 240–520 s), shutter rattle, rolling can. **Emitters:** vending hum + clunks, neon buzz. **Walls:** gutter streams. Wet asphalt + puddles. Reverb 0.9 s. | — |
| Title | `Title` | Softer alley + title music. | — |
| LastTrain | `LastTrain*` | TrainAudio (train owner) keeps the train; here: hand straps, train-floor steps, small-car reverb. | 0.45 |
| CarPark | `CarPark*` | Concrete room tone, far rain under the decks, open rain/wind at the edges, echoing recorded drips, creaks, far sirens, fluorescent hum (off when the lights go out), exit-sign buzz. Concrete steps, wet under open sky. Reverb 2.3 s, strong send. | 0.85 |
| Vending | `Vending*` | 宵町地下街, underground. VendingWorld (vending owner) plays its own room tone, stairwell rain, machine hums and fan, so this profile adds only the city rumbling through the ground, a far drip, far clanks and a 1.5 s concourse reverb. Concrete steps. | 0.6 |
| Ledger | `Ledger*` | Rain from inside, faint city, fluorescent hum, wood steps (tatami/carpet where named), small-room reverb. Ledger cues via `LedgerRoom.Sfx`. | 0.5 |
| Dev / Default | `Dev_*` / other | Far rain + city hum. | — |

## Content
Two sources, packed into `Unity/Assets/HollowHours/Art/Audio` (388 clips):
1. **Synthetic base library** — `tools/audio/synth_audio.py` + `hhdsp.py` (original, CC0): emitters (neon, fluorescent,
   vending, air-con, gutter, downpipe), drips, splashes, sirens (Japanese ambulance two-tone etc.), clanks, shutters,
   cans, car-park creaks/scrapes, train straps, jump/land/crawl, the original UI set, the original stingers, title
   music, Loop hooks (`Resources/Audio/Loop/*`) and Car Park `ProceduralSfx` ids (`Resources/Audio/CarPark/*`).
2. **Recorded layers + wave-3 content** — `tools/audio/extra_audio.py` (sources below), same relative paths win:

| Group | Clips |
|---|---|
| beds | `amb_rain_open_loop` (steadiest 30 s of a 12-min CC0 rain recording + synthetic near drops, 30 s), `amb_rain_far_loop`, `amb_rain_covered_loop` (window rain + wall-filtered downpour), `amb_wind_loop` (storm recording, 28.5 s), 4 recorded gusts, `amb_city_hum_loop` (synthetic hum + far traffic recording) |
| steps | **8 surfaces** (asphalt, puddle, concrete, metal, train, wood, tatami, carpet) × soft/hard × 8, built from recorded steps (subway/stone/wood/kdd sets) with surface layers (puddle splashes, metal ring, hollow train floor, soft tatami/carpet), matched per bank to −18 LUFS before the surface offsets; 8 recorded cloth/gear |
| hunter | heavy boots on concrete/asphalt/puddle/metal (pitched 0.8–0.88, armour layer) ×6 each, gear rattles, armour creaks, breathing behind the visor (calm 10.2 s loop, hard 8 s loop; recorded breathing pitched down through a visor filter), exhales, lock-on, bark (formant synth), strike whoosh + tail, hit, pry-bar scrape |
| foley | body falls ×4, heavy landings ×4, vault, slide, stumble, grab |
| carpark | 4 fictional car alarms (`cp_alarm_loop_00–03`: whoop, two-tone yelp, chirp-trill, pulse horn; loop-exact), arm/disarm chirps, breaker off/on, `glass` and `impact` (can) for `ProceduralSfx`, 6 echoing recorded drips |
| ledger | bell, drum clicks ×3, bolts, vault open, trap, collect, books closed, box open |
| distant | far helicopter (26 s), far trains ×2 (16 s) |
| crows | 5 dawn crow series (recorded, pitched toward large-billed crow, street echo) |
| ui | error, reveal, seal (hanko press) |
| stingers | hunter spotted, Lantern lit, story reveal / hit / soft |
| score | 4 stems × 30 s (72 bpm, on D with the flat 2nd Eb as the tension): bed = bowed low D drone + sub + air; pulse = felt-muted low hits on 1 and 3, soft ticks on 2 and 4 (a slow heartbeat clock); high = glassy D6/Eb6 rub + bowed-metal shimmer in 3 swells; chase = driving taiko-like 8ths, off-beat metal, gritty D-D-Eb-D bass. `mus_opening_loop` (64 s): slow bells in D miyako-bushi over a warm pad |
| story | broadcast chimes up/down (original 4-note vibraphone through outdoor horns, slapback from horns streets away), `story_station` (platform tone, idling train, original departure melody, door chime, doors), `story_blackout` (hum sags to nothing, transformer clunk, far districts going out), `phone_buzz`, `torch_click` |
| emitters | `emit_torch_loop` (the hunter's helmet torch hum) |

**Import settings** (`Scripts/Editor/Audio/AudioImportRules.cs` v4; default + Android override):

| Category | Format | Load type | Other |
|---|---|---|---|
| Beds | Vorbis q0.5 | compressed in memory | stereo |
| Music (title, opening) | Vorbis q0.45 | streaming | |
| Score stems `mus_tension*` | Vorbis q0.4 | compressed in memory, preload | sample-locked, no 4 parallel streams |
| Sirens, helicopter, far trains | Vorbis q0.4 | streaming | mono, 32 kHz |
| Other ambient one-shots | Vorbis q0.5 | compressed in memory | mono |
| Emitters, Foley | ADPCM | compressed in memory | mono |
| SFX/ (hunter, car park, ledger, story) | ADPCM | compressed in memory, preload | mono |
| UI | ADPCM | decompress on load | lowest latency |
| Stingers | Vorbis q0.55 | compressed in memory | |
| Voice | Vorbis q0.6 | compressed in memory | mono, 22 kHz |

## Voices
- **Engine:** Kokoro-82M (hexgrad, Apache-2.0), ONNX build (kokoro-onnx, MIT), G2P misaki/pyopenjtalk. 615 MB peak.

| Role | Voice | Speed | Processing (`voice_fx.py`) |
|---|---|---|---|
| pa (train) | `jf_alpha` | 0.92 | ceiling speakers in a car, 280 Hz–5.2 kHz, 3 speakers, small-car reverb, hiss/hum, clicks |
| alarm | `jf_tebukuro` | 1.08 | harder band, more drive |
| speaker (car park) | `jm_kumo` | 0.85 | 350 Hz–3.4 kHz horn, drive, crackle, power-on thump, concrete reverb, far-horn slap |
| clerk (Ledger 番頭) | `jm_kumo` | 0.8 | brass speaking tube, small warm room, lid click |
| guide (夜間放送, director) | `jf_alpha` | 0.86 | municipal outdoor horns: hard horn band + drive, the same line from 3 horns streets away (0.31/0.74/1.32 s, duller), long city wash |
| station (cold-open PA) | `jf_alpha` | 0.95 | platform ceiling speakers (28/61/97 ms), big hard hall |
| mall (館内放送, vending) | `jf_nezumi` | 0.95 | soft ceiling speakers, tiled concourse, mains hum |

- **Lines** (`tools/audio/voice_lines.json`, 70): train PA ×8 + alarms ×2 + `pa_04s`, car-park speaker ×8, clerk ×12,
  story ×27 (director's 21 + dusk 4–6 lights and Grace +4–6 days so every `DuskJP`/`ClearedJP` variant has a clip),
  mall ×13. Kana `reading`s fix the counters (三つ→みっつ, 一日→いちにち, 四日→よっか …).
- **Generated:** all 70 (Kokoro pass on 2026-12-22: 59 new lines, 664 MB peak, ~8 s per line). Readings fixed
  after a G2P dry run: 裏面→うらめん, 一分→いっぷん, 一本→いっぽん (the dry run, `--dry-run`, prints the phonemes;
  check it before every pass).
- **Not voiced (on purpose):** survivors' thoughts (`StoryLines.Think`, director's request), dynamic lines with numbers
  (dawn survivor count, Ledger chat).
- **Licence:** Kokoro Apache-2.0; `jf_tebukuro`, `jf_gongitsune`, `jf_nezumi`, `jm_kumo` were trained on koniwa corpus
  audio read by TNC announcers (CC BY 3.0) — credited to be safe. `jf_alpha`'s source is undisclosed.
- **VOICEVOX** would likely have better pitch accent and allows commercial use with a credit, but its downloader asks
  the user to accept the terms personally, so it was not used. **Rejected:** Coqui XTTS (non-commercial), Windows
  voices, VOICEVOX characters that need prior approval.

## Sources (recordings — all CC0, OpenGameArt; full rows in docs/CREDITS.md)
Downloaded by `fetch_audio.py` into `art/generated/audio_dl/<key>/` with a `SOURCE.txt` (URL, author, licence) each;
only audio members of archives are extracted (untrusted data, own directory, Python `-I`). Every clip is processed
(cut, filtered, pitched, re-spatialised with synthetic IRs, loudness-matched), never used raw.
kresiek-the-furry (rain), ylmir (window rain), tsorthan-grove (storm wind), ignasd (traffic, crows), zeroisnotnull
(crow), qubodup (drips, splashes, Fantozzi's stone steps), gboxmikefozzy (subway steps), mikeask (wood steps,
breathing), tinyworlds (mixed steps, glass), haeldb (leather/cloth/armour — dual OGA-BY/CC0, used under CC0),
artisticdude (swishes), bmaczero (metal impacts), rubberduck (metal & wood, falls, splashes), wuxiascrub (helicopter).
kenney.nl was not usable (HTTP 403 to scripts) and was not worked around.

## What was checked, and how
- **`check_audio.py --unity`** (the packed set: 377 library clips + 11 voice clips): 0 problems.
  - Every clip: finite, no clipping (no sample ≥ 0.999), DC < 0.01, not silent, starts within 25 ms (one-shots).
  - Every loop (26): wrap-point jump ≤ 0.9× the loop's own 99.5th-percentile step and spectral flux across the seam
    ≤ 1.1× its 95th percentile (rain open 0.32/0.97, car alarms ≤ 0.89/1.0, score stems ≤ 0.31/0.91).
  - Loudness (BS.1770 gated) per category, median: footsteps −22.1 LUFS (bank-matched within each surface), Foley
    −21.8, hunter −17.3, car park −12.2 (alarms are meant to carry), ledger −22.1, UI −23.9, stingers −20.9, story
    −17.2, voice −16.5, beds −23.7, score stems −25.6 (four layers sum), ambient one-shots −19.0. Intentional quiet
    outliers flagged as warnings only: car-park room tone, city hum, armour creaks.
- **Score stems:** identical length (30.000 s) and rate; seams clean; `AudioBuilder.Check` re-verifies on device import.
- **Previews** (`art/renders/audio/`): `preview_chase.wav` (45 s hunt: 3-s RMS rises −28 → −17 dB through spotted /
  chase / strike and falls back to −31), `preview_score.wav` (stems over danger 0→1→0: −31 → −23 → −31 dB),
  `preview_story.wav`, `preview_footsteps.wav` (8 surfaces), `preview_ui_stingers.wav`, plus alley/carpark/train/ledger.
- **Play-mode test** `AudioPlayModeTests` (EditMode-hosted `[UnityTest]`s, like the player tests): opens Alley,
  LastTrain, CarPark and Title offline, walks the player, and writes `logs/audio_play_<scene>.txt` (every playing
  source with clip, bus, volume, 2D/3D distance; pass/fail list) plus a capture of the mixed output at the
  AudioListener, `art/renders/audio/play_<scene>.wav`. Checks: director, library and mixer in use, all 11 exposed
  parameters readable, the scene's profile, beds on Ambience, every playing source on a bus, footsteps on SFX matching
  the distance walked, TrainAudio routed, title music on Music. In the Car Park it drives the hunter offline
  (`HunterAudio.ForceStateForTests` + `CueForTests`: breathing calm → hard, torch, steps, scrape, lock-on, bark,
  strike, hit) and pushes danger: all 4 score stems play on Music, sample-locked, chase stem in at full danger.
  Batch: `-runTests -testPlatform EditMode -testFilter HollowHours.EditorTools.AudioPlayModeTests`.
- **Limit:** nobody has listened on real headphones or the phone yet; levels were set by measurement.

## Cost on the phone (estimate, Pixel 10a)
- **Memory:** ≈ 18 MB resident (beds 4.7, score stems 2.7, stingers 2.6, ambient one-shots 1.7, emitters 1.6,
  foley 1.4, hunter 1.0, rest < 0.7 each) + ≈ 4 MB streamed from disk (title/opening music, sirens, helicopter, far
  trains). `AudioBuilder.Check` prints the measured estimate after import.
- **Voices at once:** alley ≈ 5 beds + ≤ 5 emitters + 2 walls + 3–6 one-shots; car park chase ≈ 3 beds + 4 score
  stems + 3 hunter loops + alarms + steps ≈ 20, inside Unity's 32 real voices. Priorities: score 20–23, alarms 30,
  beds 40, stings 8, footsteps 90–120, emitters 160, ambient one-shots 170 — ambience gives way first.
- **CPU:** 3 raycasts/frame (+2/0.3 s walls, 1/footstep, 1/0.2 s per hunter for the spotted check only on cue);
  score danger 5×/s; mixer: 2 low-pass, 2 duck, 1 SFX Reverb; Vorbis decode for ≈ 10 sources worst case; ADPCM for the
  many short voices.

## Still needs real recordings / known gaps
- **Voices:** all 70 are TTS; a human read (GAME_DESIGN §8) would beat any TTS, above all for pitch accent.
- **Footsteps:** recorded now, but not on wet asphalt specifically; puddles are recorded splashes layered on steps.
- **Rain on a fabric awning / corrugated metal** is still synthetic.
- **Hunter bark** is a formant synth; a real muffled shout through a mask would be better.
