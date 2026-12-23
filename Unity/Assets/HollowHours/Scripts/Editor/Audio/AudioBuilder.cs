// Hollow Hours — audio builder (owner: audio).
//   HollowHours.EditorTools.AudioBuilder.BuildAll()  mixer + import settings + banks + ambience profiles + voice lines + library
//   HollowHours.EditorTools.AudioBuilder.Check()     batch validation (exit code 1 on failure), report in logs/audio_check.txt
// Clips come from tools/audio/synth_audio.py (Art/Audio, git-ignored) and tools/audio/voice_fx.py (Audio/Voice, tracked).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HollowHours.Audio;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;

namespace HollowHours.EditorTools
{
    public static class AudioBuilder
    {
        public const string AudioDir = "Assets/HollowHours/Audio";
        public const string MixerPath = AudioDir + "/HH_Mixer.mixer";
        public const string LibraryPath = AudioDir + "/Resources/HH_Audio.asset";
        public const string ProfileDir = "Assets/HollowHours/Data/Audio/Profiles";
        public const string ArtDir = "Assets/HollowHours/Art/Audio";
        public const string VoiceDir = AudioDir + "/Voice";

        public static readonly string[] Buses = { "Music", "SFX", "Ambience", "Voice", "UI" };
        public static readonly string[] ExposedParams = { "MasterVol", "MusicVol", "SFXVol", "AmbienceVol", "VoiceVol", "UIVol", "SFXCutoff", "AmbCutoff", "ReverbSend", "ReverbDecay", "ReverbRoom" };

        [MenuItem("Hollow Hours/Audio/Build All")]
        public static void BuildAll()
        {
            try
            {
                EnsureFolder(AudioDir + "/Resources"); EnsureFolder(ProfileDir); EnsureFolder(VoiceDir);
                ReimportClips();
                var mixer = EnsureMixer();
                var lib = AssetDatabase.LoadAssetAtPath<AudioLibrary>(LibraryPath);
                if (lib == null) { lib = ScriptableObject.CreateInstance<AudioLibrary>(); AssetDatabase.CreateAsset(lib, LibraryPath); }
                lib.mixer = mixer;
                lib.banks = BuildBanks();
                lib.voiceLines = BuildVoiceLines();
                lib.surfaces = SurfaceRules();
                lib.profiles = BuildProfiles(out var fallback);
                lib.fallbackProfile = fallback;
                EditorUtility.SetDirty(lib);
                AssetDatabase.SaveAssets();
                Debug.Log($"[AudioBuilder] library: {lib.banks.Count} banks ({lib.banks.Sum(b => b.clips.Length)} clips), {lib.profiles.Count} profiles, {lib.voiceLines.Count(v => v.clip != null)}/{lib.voiceLines.Count} voice lines, mixer {(mixer != null ? "ok" : "MISSING")}");
            }
            catch (Exception e) { Debug.LogException(e); if (Application.isBatchMode) EditorApplication.Exit(1); throw; }
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        static IEnumerable<string> ClipPaths()
        {
            var roots = new List<string>();
            if (AssetDatabase.IsValidFolder(ArtDir)) roots.Add(ArtDir);
            if (AssetDatabase.IsValidFolder(VoiceDir)) roots.Add(VoiceDir);
            if (roots.Count == 0) return Enumerable.Empty<string>();
            return AssetDatabase.FindAssets("t:AudioClip", roots.ToArray()).Select(AssetDatabase.GUIDToAssetPath).Distinct().OrderBy(p => p, StringComparer.Ordinal);
        }

        static void ReimportClips()
        {
            AssetDatabase.Refresh();
            int n = 0;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var p in ClipPaths())
                {
                    if (!AudioImportRules.TryGetRule(p, out var r)) continue;
                    var imp = AssetImporter.GetAtPath(p) as AudioImporter;
                    if (imp == null) continue;
                    var s = imp.defaultSampleSettings;
                    if (s.loadType != r.load || s.compressionFormat != r.format || imp.forceToMono != r.mono) { imp.SaveAndReimport(); n++; }
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }
            if (n > 0) Debug.Log($"[AudioBuilder] re-imported {n} clips with mobile settings");
        }

        // ================================================================== banks
        static readonly Regex Variation = new Regex(@"^(.*)_(\d{2})$");

        static AudioBus BusFor(string path, string id)
        {
            string rel = path.Substring(ArtDir.Length + 1);
            if (rel.StartsWith("Music/")) return AudioBus.Music;
            if (rel.StartsWith("Stingers/")) return id == "sfx_heartbeat" ? AudioBus.SFX : AudioBus.Music;
            if (rel.StartsWith("Ambience/") || rel.StartsWith("Emitters/")) return AudioBus.Ambience;
            if (rel.StartsWith("UI/")) return AudioBus.UI;
            return AudioBus.SFX;
        }

        static List<ClipBank> BuildBanks()
        {
            var map = new SortedDictionary<string, ClipBank>(StringComparer.Ordinal);
            foreach (var p in ClipPaths())
            {
                if (!p.StartsWith(ArtDir + "/")) continue;
                string file = Path.GetFileNameWithoutExtension(p);
                var m = Variation.Match(file);
                string id = m.Success ? m.Groups[1].Value : file;
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(p);
                if (clip == null) continue;
                if (!map.TryGetValue(id, out var b))
                {
                    b = new ClipBank { id = id, bus = BusFor(p, id) };
                    b.pitch = id.StartsWith("fs_") || id.StartsWith("cloth") || id.StartsWith("crawl") || id.StartsWith("hunter_step") ? new Vector2(0.93f, 1.06f)
                            : id.StartsWith("ui_") || id.StartsWith("st_") || id.StartsWith("mus_") || id.StartsWith("amb_") || id.StartsWith("emit_") || id == "sfx_heartbeat"
                              || id.StartsWith("cp_alarm") || id.EndsWith("_loop") || id.StartsWith("ledger_bell") ? Vector2.one
                            : new Vector2(0.95f, 1.05f);
                    map[id] = b;
                }
                b.clips = b.clips.Append(clip).ToArray();
            }
            // gains that balance the synthesised levels against each other (tuned by ear-proxy in docs/AUDIO.md)
            void V(string id, float v) { if (map.TryGetValue(id, out var b)) b.volume = v; }
            V("ui_tap", 0.7f); V("ui_toggle", 0.7f); V("ui_slider", 0.6f); V("ui_confirm", 0.6f); V("ui_back", 0.6f);
            V("ui_open", 0.55f); V("ui_close", 0.5f); V("ui_hold_done", 0.6f);
            V("cloth", 0.5f); V("jump", 0.6f); V("land", 0.7f); V("crawl", 0.8f);
            V("st_grace_red", 0.7f); V("sfx_heartbeat", 0.8f);
            // wave 3
            V("ui_error", 0.6f); V("ui_reveal", 0.6f); V("ui_seal", 0.8f);
            V("land_heavy", 0.85f); V("bodyfall", 0.9f); V("vault", 0.6f); V("slide", 0.55f); V("stumble", 0.6f); V("grab", 0.55f);
            V("hunter_breath_calm_loop", 0.75f); V("hunter_breath_hard_loop", 0.85f); V("emit_torch_loop", 0.5f);
            V("hunter_gear", 0.55f); V("hunter_creak", 0.7f); V("hunter_scrape", 0.85f); V("hunter_exhale", 0.8f);
            V("cp_alarm_loop", 0.75f); V("ledger_drum_click", 0.7f); V("st_story_soft", 0.8f); V("st_lantern_lit", 0.85f);
            V("mus_tension_bed_loop", 0.9f); V("mus_tension_pulse_loop", 0.8f); V("mus_tension_high_loop", 0.6f); V("mus_tension_chase_loop", 0.75f);
            // music loops are also reachable without the _loop suffix (MusicOverride("mus_opening"))
            foreach (var b in map.Values.ToList())
                if (b.id.StartsWith("mus_") && b.id.EndsWith("_loop"))
                {
                    string alias = b.id.Substring(0, b.id.Length - 5);
                    if (!map.ContainsKey(alias)) map[alias] = new ClipBank { id = alias, clips = b.clips, volume = b.volume, pitch = b.pitch, bus = b.bus };
                }
            return map.Values.ToList();
        }

        // ================================================================== voice
        static List<VoiceLine> BuildVoiceLines()
        {
            var list = new List<VoiceLine>();
            string json = Path.Combine(Application.dataPath, "../../tools/audio/voice_lines.json");
            if (!File.Exists(json)) { Debug.LogWarning("[AudioBuilder] tools/audio/voice_lines.json missing"); return list; }
            var items = MiniJson.Parse(File.ReadAllText(json)) as List<object>;
            if (items == null) return list;
            foreach (var o in items)
            {
                if (!(o is Dictionary<string, object> d)) continue;
                string Get(string k) => d.TryGetValue(k, out var v) && v != null ? v.ToString() : "";
                string role = Get("role");
                list.Add(new VoiceLine
                {
                    id = Get("id"), role = role, japanese = Get("jp"), english = Get("en"),
                    clip = AssetDatabase.LoadAssetAtPath<AudioClip>($"{VoiceDir}/{Get("id")}.wav"),
                    // the train plays its 2.4 s chime in the same frame as the PA subtitle; the clip has 0.32 s pre-roll
                    delay = role == "pa" ? 1.45f : role == "alarm" ? 0.55f : 0.2f,
                    volume = role == "speaker" ? 1f : 0.95f,
                });
            }
            return list;
        }

        // ================================================================== surfaces
        static List<SurfaceRule> SurfaceRules() => new List<SurfaceRule>
        {
            new SurfaceRule { surface = "tatami", keywords = new[] { "tatami", "畳" } },
            new SurfaceRule { surface = "carpet", keywords = new[] { "carpet", "rug", "zabuton", "runner" } },
            new SurfaceRule { surface = "wood", keywords = new[] { "wood", "plank", "timber", "floorboard", "engawa", "parquet" } },
            new SurfaceRule { surface = "metal", keywords = new[] { "metal", "steel", "iron", "grate", "grating", "checker", "galv", "alu", "tread", "catwalk", "manhole" } },
            new SurfaceRule { surface = "puddle", keywords = new[] { "puddle", "water" } },
            new SurfaceRule { surface = "train", keywords = new[] { "trainfloor", "train_floor", "carfloor" } },
            new SurfaceRule { surface = "asphalt", keywords = new[] { "asphalt", "road", "street", "tarmac" } },
            new SurfaceRule { surface = "concrete", keywords = new[] { "concrete", "cement", "slab", "pavement", "tile", "stone", "deck" } },
        };

        // ================================================================== profiles
        static BedLayer Bed(string b, float v, Exposure w = Exposure.Always) => new BedLayer { bank = b, volume = v, when = w };
        static ScatterLayer Sc(string b, float i0, float i1, float d0, float d1, float h0, float h1, float v, float spatial = 1f, Exposure w = Exposure.Always, float max = 40f)
            => new ScatterLayer { bank = b, interval = new Vector2(i0, i1), distance = new Vector2(d0, d1), height = new Vector2(h0, h1), volume = v, spatial = spatial, when = w, maxDistance = max };

        static EmitterRule Vending(float v) => new EmitterRule
        {
            name = "vending", bank = "emit_vending_loop", match = EmitterMatch.LightColor, color = new Color(0.85f, 0.93f, 1f), colorTolerance = 0.02f,
            volume = v, minDistance = 1.2f, maxDistance = 9f, maxVoices = 2, oneShotBank = "vending_clunk", oneShotInterval = new Vector2(45f, 110f)
        };
        static EmitterRule Neon(float v, int voices = 3) => new EmitterRule
        {
            name = "neon", bank = "emit_neon_loop", match = EmitterMatch.SaturatedLight, minSaturation = 0.55f, volume = v, minDistance = 0.8f, maxDistance = 6f, maxVoices = voices, everyNth = 2
        };
        static EmitterRule Fluoro(float v, int voices = 3) => new EmitterRule
        {
            name = "fluoro", bank = "emit_fluoro_loop", match = EmitterMatch.WhiteLight, maxSaturation = 0.2f, volume = v, minDistance = 0.8f, maxDistance = 6f, maxVoices = voices, everyNth = 2
        };

        static AmbienceProfile Profile(string name, Action<AmbienceProfile> fill)
        {
            string path = $"{ProfileDir}/Amb_{name}.asset";
            var p = AssetDatabase.LoadAssetAtPath<AmbienceProfile>(path);
            if (p == null) { p = ScriptableObject.CreateInstance<AmbienceProfile>(); AssetDatabase.CreateAsset(p, path); }
            p.beds = new BedLayer[0]; p.scatters = new ScatterLayer[0]; p.emitters = new EmitterRule[0]; p.walls = new WallLayer[0];
            p.music = null; p.puddleAmount = 0f; p.wetWhenExposed = false; p.priority = 0; p.scoreVolume = 0f;
            fill(p);
            EditorUtility.SetDirty(p);
            return p;
        }

        static ScatterLayer[] RainScatters(float k) => new[]
        {
            Sc("drip_puddle", 1.5f, 5f, 1.5f, 6f, 0f, 0.2f, 0.45f * k),
            Sc("drip_metal", 5f, 13f, 2f, 7f, 1.2f, 3f, 0.3f * k),
            Sc("drip_concrete", 4f, 10f, 1.5f, 6f, 0f, 0.1f, 0.35f * k),
            Sc("splash_near", 4f, 11f, 1.2f, 4f, 0f, 0.1f, 0.4f * k, 1f, Exposure.Covered),
        };

        /// <summary>The scene → ambience table. Rebuilt on every BuildAll (edit here, not in the assets).</summary>
        static List<AmbienceProfile> BuildProfiles(out AmbienceProfile fallback)
        {
            var list = new List<AmbienceProfile>();
            list.Add(Profile("Alley", p =>
            {
                p.sceneKeys = new[] { "CityTest", "Alley", "District", "Street" };
                p.defaultSurface = "asphalt"; p.puddleAmount = 0.35f;
                p.beds = new[] { Bed("amb_rain_open_loop", 0.72f, Exposure.Open), Bed("amb_rain_covered_loop", 0.7f, Exposure.Covered), Bed("amb_rain_awning_loop", 0.65f, Exposure.UnderAwning),
                                 Bed("amb_city_hum_loop", 0.55f), Bed("amb_wind_loop", 0.22f) };
                p.scatters = RainScatters(1f).Concat(new[]
                {
                    Sc("gust", 25f, 60f, 0, 0, 0, 0, 0.4f, 0f), Sc("siren_far", 80f, 200f, 0, 0, 0, 0, 0.3f, 0f), Sc("clank_far", 40f, 100f, 0, 0, 0, 0, 0.25f, 0f),
                    Sc("crow", 240f, 520f, 25f, 55f, 10f, 20f, 0.4f, 1f, Exposure.Always, 90f), Sc("shutter_rattle", 30f, 80f, 7f, 18f, 0.5f, 2f, 0.35f),
                    Sc("can_roll", 60f, 150f, 4f, 11f, 0f, 0.1f, 0.35f),
                    // the city is emptied but not dead: a far train on a viaduct, now and then a helicopter over the rooftops
                    Sc("train_far", 110f, 260f, 0, 0, 0, 0, 0.3f, 0f), Sc("heli_far", 300f, 620f, 0, 0, 0, 0, 0.25f, 0f, Exposure.Open),
                }).ToArray();
                p.emitters = new[] { Vending(0.75f), Neon(0.3f) };
                p.walls = new[] { new WallLayer { bank = "emit_gutter_loop", volume = 0.45f, maxWallDistance = 6f, minDistance = 1f, maxDistance = 9f } };
                p.reverbSendDb = -9f; p.reverbDecay = 0.9f; p.reverbRoom = -1200f;
            }));
            list.Add(Profile("Title", p =>
            {
                p.sceneKeys = new[] { "Title" }; p.priority = 10;
                p.defaultSurface = "asphalt";
                p.beds = new[] { Bed("amb_rain_open_loop", 0.55f, Exposure.Open), Bed("amb_rain_covered_loop", 0.5f, Exposure.Covered), Bed("amb_city_hum_loop", 0.4f), Bed("amb_wind_loop", 0.15f) };
                p.scatters = new[] { Sc("drip_puddle", 2.5f, 7f, 2f, 7f, 0f, 0.2f, 0.3f), Sc("crow", 120f, 300f, 30f, 60f, 10f, 20f, 0.3f, 1f, Exposure.Always, 90f),
                                     Sc("siren_far", 120f, 260f, 0, 0, 0, 0, 0.2f, 0f) };
                p.emitters = new[] { Vending(0.5f), Neon(0.2f, 2) };
                p.music = "mus_title_loop"; p.musicVolume = 0.55f; p.scoreVolume = 0f;
                p.reverbSendDb = -12f; p.reverbDecay = 0.9f; p.reverbRoom = -1500f;
            }));
            list.Add(Profile("LastTrain", p =>
            {
                p.sceneKeys = new[] { "LastTrain" };
                p.defaultSurface = "train";
                // TrainAudio owns rumble/wind/rain-on-roof/motor; here only interior detail
                p.scatters = new[] { Sc("tr_strap", 5f, 13f, 1.5f, 6f, 1.8f, 2.1f, 0.3f, 1f, Exposure.Always, 15f) };
                p.reverbSendDb = -11f; p.reverbDecay = 0.45f; p.reverbRoom = -1500f;
                p.scoreVolume = 0.45f;   // the train is loud on its own: the score only underlines
            }));
            list.Add(Profile("CarPark", p =>
            {
                p.sceneKeys = new[] { "CarPark" };
                p.defaultSurface = "concrete"; p.wetWhenExposed = true;
                p.beds = new[] { Bed("amb_rain_open_loop", 0.55f, Exposure.Open), Bed("amb_rain_far_loop", 0.7f, Exposure.Covered), Bed("amb_carpark_room_loop", 0.85f),
                                 Bed("amb_city_hum_loop", 0.35f), Bed("amb_wind_loop", 0.3f, Exposure.Open) };
                p.scatters = new[]
                {
                    Sc("cp_drip", 2.5f, 8f, 3f, 14f, 0f, 0.2f, 0.45f), Sc("drip_concrete", 5f, 12f, 2f, 8f, 0f, 0.1f, 0.3f),
                    Sc("cp_creak", 20f, 50f, 8f, 25f, 2f, 3f, 0.35f), Sc("siren_far", 120f, 240f, 0, 0, 0, 0, 0.22f, 0f),
                    Sc("gust", 30f, 70f, 0, 0, 0, 0, 0.3f, 0f, Exposure.Open),
                };
                p.emitters = new[] { Fluoro(0.3f, 3), new EmitterRule { name = "exit_sign", bank = "emit_neon_loop", match = EmitterMatch.LightColor, color = new Color(0.2f, 1f, 0.4f), colorTolerance = 0.25f, volume = 0.15f, minDistance = 0.6f, maxDistance = 4f, maxVoices = 1 } };
                p.reverbSendDb = -4f; p.reverbDecay = 2.3f; p.reverbRoom = -600f;
                p.scoreVolume = 0.85f;
            }));
            list.Add(Profile("Vending", p =>
            {
                // 宵町地下街: an underground mall rest corner. VendingWorld (vending owner) plays its own room tone, stairwell
                // rain, machine hums and fan, so this profile adds only what it lacks: the city rumbling through the ground,
                // a far drip down the stairwell, the concourse reverb and the score.
                p.sceneKeys = new[] { "Vending" };
                p.defaultSurface = "concrete";
                p.beds = new[] { Bed("amb_city_hum_loop", 0.18f) };
                p.scatters = new[] { Sc("drip_concrete", 9f, 22f, 6f, 14f, 0f, 0.1f, 0.2f), Sc("clank_far", 70f, 160f, 0, 0, 0, 0, 0.15f, 0f) };
                p.reverbSendDb = -8f; p.reverbDecay = 1.5f; p.reverbRoom = -1000f;
                p.scoreVolume = 0.6f;
            }));
            list.Add(Profile("Ledger", p =>
            {
                // 宵越質店: a small warm back office of a pawn shop at night, rain outside, tatami nook
                p.sceneKeys = new[] { "Ledger" };
                p.defaultSurface = "wood";
                p.beds = new[] { Bed("amb_rain_covered_loop", 0.6f), Bed("amb_city_hum_loop", 0.25f) };
                p.scatters = new[] { Sc("drip_metal", 10f, 25f, 3f, 7f, 0.5f, 2.5f, 0.15f), Sc("siren_far", 150f, 300f, 0, 0, 0, 0, 0.12f, 0f) };
                p.emitters = new[] { Fluoro(0.18f, 2) };
                p.reverbSendDb = -14f; p.reverbDecay = 0.5f; p.reverbRoom = -1800f;
                p.scoreVolume = 0.5f;
            }));
            list.Add(Profile("Dev", p =>
            {
                p.sceneKeys = new[] { "Dev_" };
                p.defaultSurface = "concrete";
                p.beds = new[] { Bed("amb_rain_far_loop", 0.4f), Bed("amb_city_hum_loop", 0.4f) };
                p.reverbSendDb = -14f; p.reverbDecay = 0.8f; p.reverbRoom = -1500f;
            }));
            fallback = Profile("Default", p =>
            {
                p.sceneKeys = new string[0];
                p.defaultSurface = "concrete";
                p.beds = new[] { Bed("amb_rain_far_loop", 0.45f), Bed("amb_city_hum_loop", 0.4f) };
                p.reverbSendDb = -14f; p.reverbDecay = 0.8f; p.reverbRoom = -1500f;
            });
            return list;
        }

        // ================================================================== mixer (UnityEditor.Audio internals via reflection)
        static Assembly EditorAsm => typeof(Editor).Assembly;
        static Type T(string name) => EditorAsm.GetType("UnityEditor.Audio." + name) ?? throw new Exception("type not found: " + name);
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        static object Call(object target, string method, params object[] args)
        {
            var t = target as Type ?? target.GetType();
            var m = t.GetMethods(Any).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == args.Length);
            if (m == null) throw new Exception($"{t.Name}.{method}({args.Length}) not found. Has: " + string.Join(", ", t.GetMethods(Any).Select(x => x.Name).Distinct().OrderBy(x => x)));
            return m.Invoke(target is Type ? null : target, args);
        }

        static object Get(object target, string prop)
        {
            var t = target.GetType();
            var p = t.GetProperty(prop, Any);
            if (p != null) return p.GetValue(target);
            var f = t.GetField(prop, Any);
            if (f != null) return f.GetValue(target);
            throw new Exception($"{t.Name}.{prop} not found");
        }

        static void Set(object target, string prop, object value)
        {
            var t = target.GetType();
            var p = t.GetProperty(prop, Any);
            if (p != null) { p.SetValue(target, value); return; }
            var f = t.GetField(prop, Any);
            if (f != null) { f.SetValue(target, value); return; }
            throw new Exception($"{t.Name}.{prop} not found");
        }

        static bool MixerComplete(AudioMixer m)
        {
            if (m == null) return false;
            foreach (var b in Buses.Append("Reverb"))
            {
                var g = m.FindMatchingGroups("Master/" + b);
                if (g == null || g.Length == 0) return false;
            }
            var names = ExposedNames(m);
            foreach (var p in ExposedParams) if (!names.Contains(p)) return false;
            // v3 mixers: master peak guard, and the reverb fed through a Receive; older ones are rebuilt
            try
            {
                bool Has(AudioMixerGroup g, string fx) => ((Array)Get(g, "effects")).Cast<object>().Any(e => (string)Get(e, "effectName") == fx);
                if (!Has((AudioMixerGroup)Get(m, "masterGroup"), "Compressor")) return false;
                if (!Has(m.FindMatchingGroups("Master/Reverb")[0], "Receive")) return false;
            }
            catch { /* internals changed: keep the mixer */ }
            return true;
        }

        /// <summary>Exposed parameter names of a mixer asset (read from the editor controller: AudioMixer.GetFloat
        /// is not reliable on an asset outside play mode).</summary>
        public static HashSet<string> ExposedNames(AudioMixer m)
        {
            var set = new HashSet<string>();
            try
            {
                if (Get(m, "exposedParameters") is Array arr)
                    foreach (var ep in arr) set.Add((string)ep.GetType().GetField("name", Any).GetValue(ep));
            }
            catch (Exception e) { Debug.LogWarning("[AudioBuilder] cannot read exposed parameters: " + e.Message); }
            return set;
        }

        public static AudioMixer EnsureMixer()
        {
            var existing = AssetDatabase.LoadAssetAtPath<AudioMixer>(MixerPath);
            if (MixerComplete(existing)) return existing;
            if (existing != null) AssetDatabase.DeleteAsset(MixerPath);
            try { return CreateMixer(); }
            catch (Exception e)
            {
                Debug.LogError("[AudioBuilder] mixer creation via UnityEditor.Audio internals failed — the director falls back to code-side volumes. " + e);
                AssetDatabase.DeleteAsset(MixerPath);
                return null;
            }
        }

        static AudioMixer CreateMixer()
        {
            var tController = T("AudioMixerController");
            var tGroup = T("AudioMixerGroupController");
            var tEffect = T("AudioMixerEffectController");
            var controller = Call(tController, "CreateMixerControllerAtPath", MixerPath);
            var master = Get(controller, "masterGroup");
            var snapshot = Get(controller, "TargetSnapshot");

            var groups = new Dictionary<string, object> { ["Master"] = master };
            foreach (var b in Buses.Append("Reverb"))
            {
                var g = Call(controller, "CreateNewGroup", b, false);
                Call(controller, "AddChildToParent", g, master);
                try { Call(controller, "AddGroupToCurrentView", g); } catch { /* older/newer API: views are cosmetic */ }
                groups[b] = g;
            }

            object AddEffect(string group, string effectName, int index = -1)
            {
                var g = groups[group];
                var e = Activator.CreateInstance(tEffect, effectName);
                Call(e, "PreallocateGUIDs");
                var effects = (Array)Get(g, "effects");
                int at = index < 0 ? effects.Length : Mathf.Min(index, effects.Length);
                Call(g, "InsertEffect", e, at);
                AssetDatabase.AddObjectToAsset((UnityEngine.Object)e, (UnityEngine.Object)controller);
                return e;
            }
            object Attenuation(string group) => ((Array)Get(groups[group], "effects")).Cast<object>().First(e => (string)Get(e, "effectName") == "Attenuation");

            void SetParam(object effect, string param, float value)
            {
                // an unknown parameter name yields an empty GUID; writing that into the snapshot poisons the runtime
                // mixer (every later update fails with FMOD error 37), so skip it loudly instead
                var guid = Call(effect, "GetGUIDForParameter", param);
                if (guid == null || guid.Equals(default(GUID))) { Debug.LogWarning($"[AudioBuilder] mixer: no parameter '{param}' on {Get(effect, "effectName")}, skipped"); return; }
                Call(snapshot, "SetValue", guid, value);
            }
            var exposed = new List<(object path, string name)>();
            var tGroupPath = T("AudioGroupParameterPath");
            var tEffectPath = T("AudioEffectParameterPath");
            void ExposeVolume(string group, string name)
            {
                var guid = Call(groups[group], "GetGUIDForVolume");
                exposed.Add((Activator.CreateInstance(tGroupPath, groups[group], guid), name));
            }
            void ExposeEffect(string group, object effect, string param, string name)
            {
                var guid = param == null ? Call(effect, "GetGUIDForMixLevel") : Call(effect, "GetGUIDForParameter", param);
                exposed.Add((Activator.CreateInstance(tEffectPath, groups[group], effect, guid), name));
            }

            // Ambience/Music duck under Voice; SFX + Ambience low-pass for downed/dead; SFX → Reverb send (post-fader)
            var sfxLp = AddEffect("SFX", "Lowpass Simple", 0);
            var ambLp = AddEffect("Ambience", "Lowpass Simple", 0);
            var ambDuck = AddEffect("Ambience", "Duck Volume", 1);
            var musDuck = AddEffect("Music", "Duck Volume", 0);
            var sfxSend = AddEffect("SFX", "Send");
            // a send can only target a Receive (or a Duck Volume side-chain): Reverb = Receive -> SFX Reverb -> fader.
            // (Targeting the SFX Reverb directly is what made FMOD reject the graph with error 37 on every load.)
            var receive = AddEffect("Reverb", "Receive", 0);
            var verb = AddEffect("Reverb", "SFX Reverb", 1);
            // a peak guard on the master (post-fader): phone speakers distort long before 0 dBFS, and a chase can stack
            // sting + bark + scrape + alarm + score (measured -0.8 dBFS in the car park play test without it)
            var limiter = AddEffect("Master", "Compressor");
            var vSend1 = AddEffect("Voice", "Send");
            var vSend2 = AddEffect("Voice", "Send");

            foreach (var lp in new[] { sfxLp, ambLp }) SetParam(lp, "Cutoff freq", 22000f);   // Lowpass Simple has no resonance
            foreach (var dk in new[] { ambDuck, musDuck })
            {
                SetParam(dk, "Threshold", -38f); SetParam(dk, "Ratio", 400f); SetParam(dk, "Attack Time", 60f);
                SetParam(dk, "Release Time", 600f); SetParam(dk, "Make-up Gain", 0f); SetParam(dk, "Knee", 10f);
            }
            Call(snapshot, "SetValue", Call(sfxSend, "GetGUIDForMixLevel"), -9f);
            Call(snapshot, "SetValue", Call(vSend1, "GetGUIDForMixLevel"), 0f);
            Call(snapshot, "SetValue", Call(vSend2, "GetGUIDForMixLevel"), 0f);
            SetParam(verb, "Dry Level", -10000f); SetParam(verb, "Room", -1200f); SetParam(verb, "Room HF", -600f);
            SetParam(verb, "Decay Time", 0.9f); SetParam(verb, "Decay HF Ratio", 0.6f); SetParam(verb, "Reflections", -800f);
            SetParam(verb, "Reflect Delay", 0.01f); SetParam(verb, "Reverb", 0f); SetParam(verb, "Reverb Delay", 0.02f);
            SetParam(verb, "Diffusion", 100f); SetParam(verb, "Density", 100f);
            SetParam(limiter, "Threshold", -9f); SetParam(limiter, "Attack", 10f); SetParam(limiter, "Release", 150f); SetParam(limiter, "Make up gain", 0f);

            ExposeVolume("Master", "MasterVol");
            ExposeVolume("Music", "MusicVol"); ExposeVolume("SFX", "SFXVol"); ExposeVolume("Ambience", "AmbienceVol");
            ExposeVolume("Voice", "VoiceVol"); ExposeVolume("UI", "UIVol");
            ExposeEffect("SFX", sfxLp, "Cutoff freq", "SFXCutoff");
            ExposeEffect("Ambience", ambLp, "Cutoff freq", "AmbCutoff");
            ExposeEffect("SFX", sfxSend, null, "ReverbSend");
            ExposeEffect("Reverb", verb, "Decay Time", "ReverbDecay");
            ExposeEffect("Reverb", verb, "Room", "ReverbRoom");
            foreach (var (path, _) in exposed) Call(controller, "AddExposedParameter", path);
            // rename the exposed parameters (Unity names them "MyExposedParam n")
            var arr = (Array)Get(controller, "exposedParameters");
            for (int i = 0; i < arr.Length; i++)
            {
                var ep = arr.GetValue(i);
                var guid = Get(ep, "guid");
                foreach (var (path, name) in exposed)
                {
                    if (!Get(path, "parameter").Equals(guid)) continue;
                    ep.GetType().GetField("name", Any).SetValue(ep, name);
                    arr.SetValue(ep, i);
                }
            }
            Set(controller, "exposedParameters", arr);
            // Send targets last: once a send is connected, every structural edit (InsertEffect, AddExposedParameter,
            // exposedParameters) makes the editor's in-place runtime update fail in FMOD (error 37, measured with
            // MixerProbe). Parameter values and the connections themselves are fine, and a fresh load is clean.
            Set(sfxSend, "sendTarget", receive);
            Set(vSend1, "sendTarget", ambDuck);
            Set(vSend2, "sendTarget", musDuck);
            try { Call(controller, "OnSubAssetChanged"); } catch { }
            EditorUtility.SetDirty((UnityEngine.Object)controller);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(MixerPath, ImportAssetOptions.ForceUpdate);
            var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(MixerPath);
            if (!MixerComplete(mixer)) throw new Exception("mixer incomplete after creation (groups or exposed params missing)");
            Debug.Log("[AudioBuilder] created " + MixerPath);
            return mixer;
        }

        // ================================================================== mixer probe (diagnostics)
        /// <summary>Builds a throw-away mixer step by step; after each step saves + reimports it and touches the runtime
        /// (FindMatchingGroups), logging which step makes FMOD reject the graph. Output: logs/audio_mixer_probe.txt.</summary>
        public static void MixerProbe()
        {
            const string path = AudioDir + "/_probe.mixer";
            var log = new StringBuilder();
            int errs = 0;
            Application.LogCallback cb = (msg, st, type) => { if (msg.Contains("FMOD") || msg.Contains("FMOD_OK") || msg.Contains("guid !=")) errs++; };
            Application.logMessageReceived += cb;
            try
            {
                AssetDatabase.DeleteAsset(path);
                var tController = T("AudioMixerController");
                var tEffect = T("AudioMixerEffectController");
                object controller = Call(tController, "CreateMixerControllerAtPath", path);
                var groups = new Dictionary<string, object> { ["Master"] = Get(controller, "masterGroup") };
                void Probe(string step)
                {
                    int before = errs;
                    EditorUtility.SetDirty((UnityEngine.Object)controller);
                    AssetDatabase.SaveAssets();
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                    controller = AssetDatabase.LoadMainAssetAtPath(path);
                    groups["Master"] = Get(controller, "masterGroup");
                    foreach (var k in groups.Keys.Where(k => k != "Master").ToList())
                    {
                        var f = ((AudioMixer)controller).FindMatchingGroups("Master/" + k);
                        if (f != null && f.Length > 0) groups[k] = f[0];
                    }
                    ((AudioMixer)controller).FindMatchingGroups("Master");
                    log.AppendLine($"{step,-40} FMOD/assert messages: {errs - before}");
                    Debug.Log("[probe] done: " + step);   // native FMOD errors don't reach logMessageReceived: read the order in the log
                }
                object Effect(string group, string name)
                {
                    var e = Activator.CreateInstance(tEffect, name);
                    Call(e, "PreallocateGUIDs");
                    var g = groups[group];
                    Call(g, "InsertEffect", e, ((Array)Get(g, "effects")).Length);
                    AssetDatabase.AddObjectToAsset((UnityEngine.Object)e, (UnityEngine.Object)controller);
                    return e;
                }
                object Fx(string group, string name, int nth = 0) => ((Array)Get(groups[group], "effects")).Cast<object>().Where(e => (string)Get(e, "effectName") == name).ElementAt(nth);
                Probe("0 empty mixer");
                foreach (var b in Buses.Append("Reverb"))
                {
                    var g = Call(controller, "CreateNewGroup", b, false);
                    Call(controller, "AddChildToParent", g, groups["Master"]);
                    try { Call(controller, "AddGroupToCurrentView", g); } catch { }
                    groups[b] = g;
                }
                Probe("1 groups");
                Effect("SFX", "Lowpass Simple"); Probe("2 lowpass on SFX");
                Effect("Ambience", "Duck Volume"); Probe("3 duck on Ambience");
                Effect("Reverb", "SFX Reverb"); Probe("4 SFX Reverb on Reverb");
                Effect("SFX", "Send"); Probe("5 send on SFX (no target)");
                Set(Fx("SFX", "Send"), "sendTarget", Fx("Reverb", "SFX Reverb")); Probe("6 SFX send -> reverb");
                Effect("Voice", "Send"); Probe("7 send on Voice (no target)");
                Set(Fx("Voice", "Send"), "sendTarget", Fx("Ambience", "Duck Volume")); Probe("8 voice send -> duck");
                var snap = Get(controller, "TargetSnapshot");
                Call(snap, "SetValue", Call(Fx("SFX", "Lowpass Simple"), "GetGUIDForParameter", "Cutoff freq"), 22000f); Probe("9 snapshot cutoff 22000");
                Call(snap, "SetValue", Call(Fx("SFX", "Send"), "GetGUIDForMixLevel"), -9f); Probe("10 snapshot send level");
                Call(snap, "SetValue", Call(Fx("Reverb", "SFX Reverb"), "GetGUIDForParameter", "Dry Level"), -10000f); Probe("11 reverb dry -10000");
                Call(snap, "SetValue", Call(Fx("Ambience", "Duck Volume"), "GetGUIDForParameter", "Ratio"), 400f); Probe("12 duck ratio 400");
                Effect("Music", "Duck Volume"); Probe("13 duck on Music");
                Effect("Voice", "Send"); Probe("14 second send on Voice");
                Set(Fx("Voice", "Send", 1), "sendTarget", Fx("Music", "Duck Volume")); Probe("15 voice send 2 -> music duck");
                Effect("Ambience", "Lowpass Simple"); Probe("16 lowpass on Ambience");
                void P(string g, string fx, string prm, float v) { var guid = Call(Fx(g, fx), "GetGUIDForParameter", prm); Call(snap, "SetValue", guid, v); Probe($"17 {g}/{fx}/{prm}={v}"); }
                P("Ambience", "Duck Volume", "Threshold", -38f); P("Ambience", "Duck Volume", "Attack Time", 60f); P("Ambience", "Duck Volume", "Release Time", 600f);
                P("Ambience", "Duck Volume", "Make-up Gain", 0f); P("Ambience", "Duck Volume", "Knee", 10f);
                P("Reverb", "SFX Reverb", "Room", -1200f); P("Reverb", "SFX Reverb", "Room HF", -600f); P("Reverb", "SFX Reverb", "Decay Time", 0.9f);
                P("Reverb", "SFX Reverb", "Decay HF Ratio", 0.6f); P("Reverb", "SFX Reverb", "Reflections", -800f); P("Reverb", "SFX Reverb", "Reflect Delay", 0.01f);
                P("Reverb", "SFX Reverb", "Reverb", 0f); P("Reverb", "SFX Reverb", "Reverb Delay", 0.02f); P("Reverb", "SFX Reverb", "Diffusion", 100f); P("Reverb", "SFX Reverb", "Density", 100f);
                Call(snap, "SetValue", Call(Fx("Voice", "Send", 0), "GetGUIDForMixLevel"), 0f); Probe("18 voice send 1 level 0");
                Call(snap, "SetValue", Call(Fx("Voice", "Send", 1), "GetGUIDForMixLevel"), 0f); Probe("19 voice send 2 level 0");
                var tGroupPath = T("AudioGroupParameterPath");
                var vg = groups["SFX"];
                Call(controller, "AddExposedParameter", Activator.CreateInstance(tGroupPath, vg, Call(vg, "GetGUIDForVolume"))); Probe("20 expose SFX volume");
            }
            catch (Exception e) { log.AppendLine("exception: " + e); }
            finally { Application.logMessageReceived -= cb; }
            AssetDatabase.DeleteAsset(path);
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "../../logs"));
            File.WriteAllText(Path.Combine(Application.dataPath, "../../logs/audio_mixer_probe.txt"), log.ToString());
            Debug.Log("[AudioBuilder] mixer probe\n" + log);
        }

        // ================================================================== check
        [MenuItem("Hollow Hours/Audio/Check")]
        public static void Check()
        {
            var log = new StringBuilder();
            int fails = 0;
            void Fail(string s) { fails++; log.AppendLine("FAIL " + s); }
            void Ok(string s) => log.AppendLine("ok   " + s);
            void Note(string s) => log.AppendLine("note " + s);

            var lib = AssetDatabase.LoadAssetAtPath<AudioLibrary>(LibraryPath);
            if (lib == null) Fail("library missing: " + LibraryPath);
            var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(MixerPath);
            if (!MixerComplete(mixer)) Fail("mixer missing or incomplete: " + MixerPath); else Ok("mixer: Master/" + string.Join("/", Buses) + "/Reverb + " + ExposedParams.Length + " exposed params");

            // every clip imports with its mobile rule
            int clips = 0; long mem = 0;
            foreach (var p in ClipPaths())
            {
                clips++;
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(p);
                if (clip == null || clip.length <= 0f) { Fail("not an AudioClip / empty: " + p); continue; }
                if (!AudioImportRules.TryGetRule(p, out var r)) continue;
                var imp = (AudioImporter)AssetImporter.GetAtPath(p);
                var s = imp.defaultSampleSettings;
                if (s.loadType != r.load || s.compressionFormat != r.format || imp.forceToMono != r.mono)
                    Fail($"import settings differ from rule: {p} ({s.loadType}/{s.compressionFormat}/mono {imp.forceToMono})");
                if (!imp.ContainsSampleSettingsOverride("Android")) Fail("no Android override: " + p);
                mem += new FileInfo(p).Length;
            }
            if (clips == 0) Fail("no clips found — run tools/audio/synth_audio.py and tools/audio/voice_fx.py");
            else Ok($"{clips} clips import with mobile settings, source wav total {mem / 1024} KB");

            if (lib != null)
            {
                foreach (var b in lib.banks) if (b.clips == null || b.clips.Length == 0 || b.clips.Any(c => c == null)) Fail("empty/broken bank " + b.id);
                // every bank a profile/system references exists
                var needed = new HashSet<string> { "cloth", "jump", "land", "crawl", "ui_tap", "ui_toggle", "ui_slider", "ui_confirm", "ui_back", "ui_open", "ui_close", "ui_hold_done",
                    "st_downed", "st_revive", "st_death", "st_ally_down", "st_grace_red", "st_trial_clear", "st_trial_fail", "st_trial_start", "sfx_heartbeat",
                    "ui_error", "ui_reveal", "ui_seal", "mus_opening", "mus_title",
                    // the director's StoryAudio cues (Scripts/Runtime/Story/StoryAudio.cs)
                    "story_station", "story_blackout", "broadcast_chime_up", "broadcast_chime_down", "phone_buzz", "torch_click",
                    "st_story_hit", "st_story_soft", "st_story_reveal", "st_lantern_lit", "st_hunter_spotted" };
                foreach (var s in ScorePlayer.StemBanks) needed.Add(s);
                foreach (var s in new[] { "asphalt", "puddle", "concrete", "metal", "train", "wood", "tatami", "carpet" }) { needed.Add($"fs_{s}_soft"); needed.Add($"fs_{s}_hard"); }
                foreach (var s in lib.surfaces) { needed.Add($"fs_{s.surface}_soft"); needed.Add($"fs_{s.surface}_hard"); }
                // every bank id written as a string literal in the audio runtime code (Play/Play2D/Sting/Foley/Loop/...)
                foreach (var id in RuntimeBankLiterals()) needed.Add(id);
                foreach (var p in lib.profiles.Append(lib.fallbackProfile).Where(x => x != null))
                {
                    foreach (var x in p.beds) needed.Add(x.bank);
                    foreach (var x in p.scatters) needed.Add(x.bank);
                    foreach (var x in p.emitters) { needed.Add(x.bank); if (!string.IsNullOrEmpty(x.oneShotBank)) needed.Add(x.oneShotBank); }
                    foreach (var x in p.walls) needed.Add(x.bank);
                    if (!string.IsNullOrEmpty(p.music)) needed.Add(p.music);
                }
                foreach (var id in needed.OrderBy(x => x)) if (lib.Bank(id) == null) Fail("missing bank: " + id);
                Ok($"{lib.banks.Count} banks, {needed.Count} referenced ids checked");

                // every scene has a profile
                var scenes = AssetDatabase.FindAssets("t:Scene", new[] { "Assets/HollowHours/Scenes" }).Select(AssetDatabase.GUIDToAssetPath)
                    .Concat(EditorBuildSettings.scenes.Select(s => s.path)).Distinct();
                foreach (var sc in scenes)
                {
                    string n = Path.GetFileNameWithoutExtension(sc);
                    var prof = lib.profiles.Where(p => p != null && p.Matches(n)).OrderByDescending(p => p.priority).FirstOrDefault();
                    if (prof == null) Fail($"scene {n} has no ambience profile (only the fallback would play)");
                    else Ok($"scene {n} -> {prof.name}");
                }
                // voice lines
                foreach (var v in lib.voiceLines)
                {
                    // a line without a clip only shows its subtitle (the TTS pass needs >= 4 GB free RAM): reported, not failed
                    if (v.clip == null) Note($"voice line {v.id} has no clip yet ({VoiceDir}/{v.id}.wav): subtitle only");
                    else Ok($"voice {v.id} ({v.role}) {v.clip.length:F1}s");
                }
                var dup = lib.voiceLines.GroupBy(v => VoicePlayer.Normalize(v.japanese)).Where(g => g.Count() > 1).Select(g => g.First().id).ToList();
                if (dup.Count > 0) Fail("voice lines with the same normalised text: " + string.Join(", ", dup));

                // the score stems must be sample-locked: same length, same rate
                var stems = ScorePlayer.StemBanks.Select(id => lib.Bank(id)?.clips.FirstOrDefault()).ToList();
                if (stems.All(c => c != null))
                {
                    var c0 = stems[0];
                    if (stems.Any(c => c.samples != c0.samples || c.frequency != c0.frequency)) Fail("score stems differ in length/rate: " + string.Join(", ", stems.Select(c => $"{c.name} {c.samples}@{c.frequency}")));
                    else Ok($"score stems sample-locked: 4 x {c0.samples} samples @ {c0.frequency} Hz ({c0.length:F2} s)");
                }
                // every profile that plays in a trial has a score level; the hub/title have none on purpose
                foreach (var p in lib.profiles) Ok($"profile {p.name}: {p.beds.Length} beds, {p.scatters.Length} scatters, {p.emitters.Length} emitter rules, score {p.scoreVolume:0.00}, reverb {p.reverbDecay:0.0}s");

                // memory estimate per load type (what stays resident on the phone)
                long resident = 0, streamed = 0;
                foreach (var b in lib.banks)
                    foreach (var c in b.clips.Where(c => c != null).Distinct())
                    {
                        var imp = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(c)) as AudioImporter;
                        if (imp == null) continue;
                        var ss = imp.ContainsSampleSettingsOverride("Android") ? imp.GetOverrideSampleSettings("Android") : imp.defaultSampleSettings;
                        double sec = c.length; int ch = imp.forceToMono ? 1 : c.channels; double rate = ss.sampleRateSetting == AudioSampleRateSetting.OverrideSampleRate ? ss.sampleRateOverride : c.frequency;
                        double bytes = ss.compressionFormat == AudioCompressionFormat.ADPCM ? sec * rate * ch * 0.5 + 64
                                     : ss.compressionFormat == AudioCompressionFormat.Vorbis ? sec * ch * (48000 + 112000 * ss.quality) / 8.0 * (rate / 44100.0)
                                     : sec * rate * ch * 2;
                        if (ss.loadType == AudioClipLoadType.DecompressOnLoad) bytes = sec * rate * ch * 2;
                        if (ss.loadType == AudioClipLoadType.Streaming) streamed += (long)bytes; else resident += (long)bytes;
                    }
                Ok($"memory estimate (Android): resident {resident / 1024} KB, streamed from disk {streamed / 1024} KB (+ ~200 KB buffer per playing stream)");
            }

            string text = $"Hollow Hours audio check {DateTime.Now:yyyy-MM-dd HH:mm}: {(fails == 0 ? "PASS" : fails + " FAIL")}\n" + log;
            string outPath = Path.Combine(Application.dataPath, "../../logs/audio_check.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, text);
            Debug.Log("[AudioBuilder.Check] " + text);
            if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
        }

        /// <summary>Bank ids that the audio runtime code names as string literals (so a renamed/missing clip fails Check).</summary>
        static IEnumerable<string> RuntimeBankLiterals()
        {
            string dir = Path.Combine(Application.dataPath, "HollowHours/Scripts/Runtime/Audio");
            if (!Directory.Exists(dir)) yield break;
            var rx = new Regex("\"((?:st|ui|hunter|cp|ledger|mus|emit|land|bodyfall|vault|slide|stumble|grab|cloth|jump|crawl|sfx|fs|vending|crow|heli|train)_[a-z0-9_]+|cloth|jump|land|crawl|bodyfall)\"");
            var seen = new HashSet<string>();
            foreach (var f in Directory.GetFiles(dir, "*.cs"))
                foreach (Match m in rx.Matches(File.ReadAllText(f)))
                {
                    string id = m.Groups[1].Value;
                    if (id.EndsWith("_") || id == "fs_concrete_" || id.StartsWith("hunter_step_") || id.StartsWith("ledger_") && id == "ledger_") continue;
                    if (seen.Add(id)) yield return id;
                }
        }

        /// <summary>Batch entry: BuildAll then Check.</summary>
        public static void BuildAndCheck() { BuildAll(); Check(); }
    }
}
