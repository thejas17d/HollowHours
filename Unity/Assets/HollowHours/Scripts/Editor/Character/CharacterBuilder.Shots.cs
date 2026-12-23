// Hollow Hours - character pipeline, in-game evidence shots (owner: character). Part of CharacterBuilder.
//   Unity.exe -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.CharacterBuilder.SceneShots
// Phone framing (2424 x 1080 landscape, rendered at half size), the real scenes and their baked lighting:
//   <tag>_tpp_<scene>.png      third-person over-the-shoulder view of one survivor with the others standing ahead
//   <tag>_group_<scene>.png    the four survivors in a loose group, eye-level, ~4 m (lobby / cut-scene distance)
//   <tag>_close_<i>_<scene>.png  face close-up at 0.75 m, 3/4 view, idle with facial life stepped for a few seconds
//   <tag>_fpp_alley.png        first person: camera at the EyeAnchor, head hidden, looking down at the body while walking
//   <tag>_hunter_<scene>.png   the hunter with torch, from a survivor's point of view (car park)
// Scenes are opened read-only (never saved). Env HH_SHOT_TAG names the set (default "s").
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HollowHours.Character;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace HollowHours.EditorTools
{
    public static partial class CharacterBuilder
    {
        [MenuItem("Hollow Hours/Character/Scene Shots")]
        public static void SceneShots()
        {
            var prefabs = Enumerable.Range(0, 8).Select(i => AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Survivor_{i:00}.prefab"))
                                    .Where(p => p != null).ToList();
            if (prefabs.Count == 0) { Debug.LogError("[Character] no survivor prefabs"); return; }
            string tag = Environment.GetEnvironmentVariable("HH_SHOT_TAG") ?? "s";
            string only = Environment.GetEnvironmentVariable("HH_SHOT_SCENES") ?? "alley,train,carpark";
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "character"));
            Directory.CreateDirectory(outDir);
            var scenes = new List<(string key, string path)>
            {
                ("alley", ScenePath), ("train", HH + "/Scenes/LastTrain.unity"), ("carpark", HH + "/Scenes/CarPark.unity"),
            };
            foreach (var (key, path) in scenes)
            {
                if (!only.Contains(key)) continue;
                if (!File.Exists(Abs(path))) { Debug.LogWarning("[Character] scene missing: " + path); continue; }
                try { ShootScene(key, path, prefabs, tag, outDir); }
                catch (Exception e) { Debug.LogError($"[Character] scene shots {key} failed: {e}"); }
            }
            Debug.Log("[Character] scene shots -> " + outDir);
        }

        static void ShootScene(string key, string scenePath, List<GameObject> prefabs, string tag, string outDir)
        {
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            Shader.SetGlobalFloat("_HH_Dryness", key == "train" ? 1f : 0f);
            var spawns = GameObject.Find("PlayerSpawns");
            Transform sp = spawns != null && spawns.transform.childCount > 0 ? spawns.transform.GetChild(0) : null;
            Vector3 origin = sp != null ? sp.position : Vector3.zero;
            Quaternion facing = sp != null ? Quaternion.Euler(0, sp.eulerAngles.y, 0) : Quaternion.identity;
            Physics.SyncTransforms();
            if (Physics.Raycast(origin + Vector3.up * 1.2f, Vector3.down, out var hit, 3f)) origin.y = hit.point.y;
            if (key == "alley")
            {
                // stand under the brightest nearby light (the spawn row is in deep shadow), as Screenshots() does
                Light best = null; float bestScore = 0f;
                foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                {
                    if (l.type == LightType.Directional || !l.enabled) continue;
                    float d = Vector3.Distance(new Vector3(l.transform.position.x, origin.y, l.transform.position.z), origin);
                    if (d > 18f) continue;
                    float score = l.intensity * l.range / (3f + d);
                    if (score > bestScore) { bestScore = score; best = l; }
                }
                if (best != null)
                {
                    var c = new Vector3(best.transform.position.x, origin.y, best.transform.position.z) + facing * Vector3.forward * 1.0f;
                    if (Physics.Raycast(c + Vector3.up * 1.5f, Vector3.down, out var h2, 4f)) { c.y = h2.point.y; origin = c; }
                }
            }
            Vector3 fwd = facing * Vector3.forward, right = facing * Vector3.right;

            var camGo = new GameObject("CharacterSceneCamera") { tag = "MainCamera", hideFlags = HideFlags.DontSave };
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.05f; cam.farClipPlane = 150f; cam.allowHDR = true; cam.allowMSAA = false;
            var acd = cam.GetUniversalAdditionalCameraData();
            acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            cam.enabled = false;
            var spawned = new List<GameObject>();

            GameObject Spawn(int i, Vector3 pos, Quaternion rot, Pose pose, float faceSeconds = 2.5f)
            {
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefabs[i % prefabs.Count]);
                go.hideFlags = HideFlags.DontSave;
                if (Physics.Raycast(pos + Vector3.up * 1.2f, Vector3.down, out var gh, 3f)) pos.y = gh.point.y;
                go.transform.SetPositionAndRotation(pos, rot);
                PoseWithController(go, pose);
                StepLife(go, faceSeconds);
                spawned.Add(go);
                return go;
            }
            void Clear() { foreach (var g in spawned) if (g != null) Object.DestroyImmediate(g); spawned.Clear(); }
            void Render(string name, int w = 1212, int h = 540)
            {
                Physics.SyncTransforms();
                // contact shadows + face/eyes: run their LateUpdate logic once more for the final pose
                foreach (var g in spawned) StepLife(g, 0f);
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 1 };
                cam.targetTexture = rt; cam.aspect = (float)w / h;
                cam.Render(); cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
                File.WriteAllBytes(Path.Combine(outDir, $"{tag}_{name}.png"), tex.EncodeToPNG());
                cam.targetTexture = null; RenderTexture.active = null;
                Object.DestroyImmediate(rt); Object.DestroyImmediate(tex);
            }
            Vector3 Up(float y) => Vector3.up * y;

            // ---- TPP: the local survivor (Kaito) seen over the shoulder, the others 3-5 m ahead, facing the camera
            var hero = Spawn(0, origin, facing, P("walk", 1.1f, Move(0, WalkSpeed)));
            Spawn(1, origin + fwd * 3.6f + right * 0.9f, facing * Quaternion.Euler(0, 160, 0), P("idle", 1.4f, null));
            Spawn(2, origin + fwd * 4.3f - right * 0.6f, facing * Quaternion.Euler(0, 200, 0), P("tense", 1.6f, p => p.SetFloat("Tension", 1f)));
            if (prefabs.Count > 3) Spawn(3, origin + fwd * 3.0f - right * 1.4f, facing * Quaternion.Euler(0, 150, 0), P("idle", 2.0f, null));
            cam.fieldOfView = 55f;
            cam.transform.position = origin - fwd * 2.6f + right * 0.55f + Up(1.75f);
            cam.transform.LookAt(origin + fwd * 3.0f + Up(1.2f));
            Render($"tpp_{key}");
            Clear();

            // ---- group at lobby distance (camera on whichever side of the spawn is open: spawns often back onto a wall)
            float side = Physics.Raycast(origin + Up(1.5f), -fwd, 4.8f) ? -1f : 1f;
            for (int i = 0; i < Math.Min(4, prefabs.Count); i++)
            {
                float off = (i - 1.5f) * 0.85f;
                Spawn(i, origin + right * off - side * fwd * (Mathf.Abs(off) * 0.25f), facing * Quaternion.Euler(0, (side > 0 ? 180f : 0f) - off * 12f, 0),
                      i == 2 ? P("tense", 1.5f, p => p.SetFloat("Tension", 1f)) : P("idle", 1.2f + i * 0.4f, null));
            }
            cam.fieldOfView = 40f;
            cam.transform.position = origin - side * fwd * 4.2f + Up(1.55f) + right * 0.3f;
            cam.transform.LookAt(origin + Up(1.05f));
            // they face the camera: their forward is -fwd
            Render($"group_{key}");
            Clear();

            // ---- face close-ups (the camera is the subject of their look: eye contact through CharacterFace)
            for (int i = 0; i < prefabs.Count; i++)
            {
                var go = Spawn(i, origin, facing * Quaternion.Euler(0, 180, 0), P("idle", 1.0f, null), 0f);
                var vis = go.GetComponent<CharacterVisuals>();
                var eye = vis.EyeAnchor.position;
                var toward = -fwd;   // the survivor faces -fwd
                cam.fieldOfView = 30f;
                cam.transform.position = eye + toward * 0.78f - right * 0.28f + Up(0.03f);
                cam.transform.LookAt(eye - Up(0.06f));
                var fc = go.GetComponent<CharacterFace>();
                if (fc != null) { fc.LookPoint = cam.transform.position; fc.HasLookPoint = true; }
                StepLife(go, 2.5f);
                Render($"close_{i:00}_{key}", 900, 900);
                Clear();
            }

            // ---- first person (alley only): head hidden, looking down at the body mid-walk
            if (key == "alley")
            {
                var go = Spawn(3 % prefabs.Count, origin, facing, P("walk", 1.0f, Move(0, WalkSpeed)));
                var vis = go.GetComponent<CharacterVisuals>();
                vis.SetFirstPerson(true);
                var e = vis.EyeAnchor;
                cam.fieldOfView = 62f;
                cam.transform.position = e.position + fwd * 0.06f;
                cam.transform.rotation = Quaternion.LookRotation(fwd * 0.55f - Vector3.up * 0.84f + right * 0.05f);
                Render("fpp_down_alley");
                cam.transform.rotation = Quaternion.LookRotation(fwd - Vector3.up * 0.3f);
                Render("fpp_fwd_alley");
                Clear();
            }

            // ---- the hunter seen by a survivor (car park, and the alley as a lighting reference)
            var hunterPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(HunterPrefabPath);
            if (hunterPrefab != null && key != "train")
            {
                var hgo = (GameObject)PrefabUtility.InstantiatePrefab(hunterPrefab);
                hgo.hideFlags = HideFlags.DontSave;
                var hp = origin + fwd * 4.5f;
                if (Physics.Raycast(hp + Vector3.up * 1.2f, Vector3.down, out var hh, 3f)) hp.y = hh.point.y;
                hgo.transform.SetPositionAndRotation(hp, facing * Quaternion.Euler(0, 190, 0));
                var ha = hgo.GetComponent<Animator>();
                ha.cullingMode = AnimatorCullingMode.AlwaysAnimate; ha.Rebind(); ha.Update(0f);
                ha.SetFloat("Speed", HunterWalk);
                for (float t = 0; t < 1.3f; t += 1f / 30f) ha.Update(1f / 30f);
                spawned.Add(hgo);
                StepLife(hgo, 0f);
                var s2 = Spawn(2, origin + right * 0.5f, facing, P("tense", 1.2f, p => p.SetFloat("Tension", 1f)));
                cam.fieldOfView = 55f;
                cam.transform.position = origin - fwd * 2.2f + right * 1.1f + Up(1.6f);
                cam.transform.LookAt(hp + Up(1.2f));
                Render($"hunter_{key}");
                Clear();
            }
            Object.DestroyImmediate(camGo);
        }

        /// <summary>Step CharacterFace (with the animator) for N seconds in edit mode, then place the contact shadow.</summary>
        static void StepLife(GameObject go, float seconds)
        {
            var anim = go.GetComponent<Animator>();
            var face = go.GetComponent<CharacterFace>();
            int frames = Mathf.Max(1, Mathf.RoundToInt(seconds * 30f));
            for (int k = 0; k < frames; k++)
            {
                if (seconds > 0f && anim != null) anim.Update(1f / 30f);
                if (face != null) face.EditorStep(1f / 30f);
            }
            var cs = go.GetComponent<ContactShadow>();
            if (cs != null) cs.Refresh();
        }
    }
}
