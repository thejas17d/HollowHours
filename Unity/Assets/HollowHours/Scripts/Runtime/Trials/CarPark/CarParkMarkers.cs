using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Trials
{
    /// <summary>
    /// Reads the spec markers (docs/trials/CAR_PARK.md) from a scene — the art scene CarPark.unity or CarPark_Greybox.unity.
    /// Group roots may sit anywhere in the hierarchy (found by exact name). Used at runtime by CarParkTrial and in the
    /// editor by CarParkLogicBuilder to validate a scene before injecting the trial.
    /// </summary>
    public class CarParkMarkers
    {
        public const float DeckHeight = 3f;

        public class Car
        {
            public int Index;
            public Transform Root, Alarm;
            public Bounds LocalBox;   // in Root space
            /// <summary>Planar distance (m) from a world point to the car body (0 inside).</summary>
            public float Distance(Vector3 world)
            {
                var l = Root.InverseTransformPoint(world);
                if (l.y < LocalBox.min.y - 0.5f || l.y > LocalBox.max.y + 0.5f) return 99f;
                float dx = Mathf.Max(0f, Mathf.Abs(l.x - LocalBox.center.x) - LocalBox.extents.x);
                float dz = Mathf.Max(0f, Mathf.Abs(l.z - LocalBox.center.z) - LocalBox.extents.z);
                return Mathf.Sqrt(dx * dx + dz * dz);
            }
        }

        public readonly Transform[] Spawns = new Transform[6];
        public readonly List<Transform> HunterStarts = new List<Transform>();
        public readonly SortedDictionary<int, List<Transform>> Patrol = new SortedDictionary<int, List<Transform>>();
        public readonly List<Transform> Fuses = new List<Transform>();   // FZ_00.. in index order (gaps skipped)
        public readonly List<string> FuseNames = new List<string>();
        public Transform Panel, Shutter;
        public readonly List<Car> Cars = new List<Car>();
        public readonly List<Transform> Stairs = new List<Transform>();
        public readonly List<Transform> Hides = new List<Transform>();
        public readonly List<Transform> Throwables = new List<Transform>();
        public int LevelCount = 4;

        public static int LevelOfY(float y) => Mathf.Max(0, Mathf.FloorToInt((y + 1f) / DeckHeight));

        public static CarParkMarkers Read(Scene scene)
        {
            var m = new CarParkMarkers();
            var roots = scene.IsValid() ? scene.GetRootGameObjects() : new GameObject[0];
            Transform Group(string name)
            {
                foreach (var r in roots) { var f = Deep(r.transform, name); if (f != null) return f; }
                return null;
            }

            var sp = Group("PlayerSpawns");
            for (int i = 0; i < 6 && sp != null; i++) m.Spawns[i] = sp.Find("SP_" + i);

            var hs = Group("Hunter");
            if (hs != null) foreach (Transform c in Sorted(hs)) if (c.name.StartsWith("HS_")) m.HunterStarts.Add(c);

            var pt = Group("Patrol");
            if (pt != null)
                foreach (var c in AllNamed(pt, "PT_"))
                {
                    var parts = c.name.Split('_');
                    if (parts.Length < 3 || !int.TryParse(parts[1], out int lvl)) continue;
                    if (!m.Patrol.TryGetValue(lvl, out var l)) m.Patrol[lvl] = l = new List<Transform>();
                    l.Add(c);
                }
            foreach (var kv in m.Patrol) kv.Value.Sort((a, b) => string.CompareOrdinal(a.name, b.name));

            var fz = Group("Fuses");
            if (fz != null) foreach (var c in AllNamed(fz, "FZ_")) { m.Fuses.Add(c); m.FuseNames.Add(c.name); }

            var exit = Group("Exit");
            if (exit != null) { m.Panel = Deep(exit, "CTRL_Shutter"); m.Shutter = Deep(exit, "Shutter"); }
            if (m.Panel == null) m.Panel = Group("CTRL_Shutter");

            var cars = Group("Cars");
            if (cars != null)
            {
                int idx = 0;
                foreach (Transform c in Sorted(cars))
                {
                    if (!c.name.StartsWith("Car_")) continue;
                    var car = new Car { Index = idx++, Root = c, Alarm = c.Find("Alarm"), LocalBox = LocalBounds(c) };
                    m.Cars.Add(car);
                }
            }

            var st = Group("Stairs");
            if (st != null) m.Stairs.AddRange(AllNamed(st, "ST_"));
            var hd = Group("Hide");
            if (hd != null) m.Hides.AddRange(AllNamed(hd, "HD_"));
            var th = Group("Throwables");
            if (th != null) m.Throwables.AddRange(AllNamed(th, "TH_"));

            int maxL = 0;
            foreach (var kv in m.Patrol) maxL = Mathf.Max(maxL, kv.Key);
            foreach (var f in m.Fuses) maxL = Mathf.Max(maxL, LevelOfY(f.position.y));
            m.LevelCount = Mathf.Max(1, maxL + 1);
            return m;
        }

        /// <summary>Human-readable problems; empty = playable.</summary>
        public List<string> Missing(int fusesNeeded = 4)
        {
            var l = new List<string>();
            if (Spawns[0] == null) l.Add("PlayerSpawns/SP_0");
            if (HunterStarts.Count == 0) l.Add("Hunter/HS_n");
            if (Patrol.Count == 0) l.Add("Patrol/PT_<level>_<nn>");
            if (Fuses.Count < fusesNeeded) l.Add($"Fuses/FZ_nn (have {Fuses.Count}, need ≥ {fusesNeeded})");
            if (Panel == null) l.Add("Exit/CTRL_Shutter");
            if (Shutter == null) l.Add("Exit/Shutter");
            return l;
        }

        public List<string> Warnings()
        {
            var w = new List<string>();
            for (int i = 1; i < 6; i++) if (Spawns[i] == null) w.Add($"PlayerSpawns/SP_{i} missing");
            if (HunterStarts.Count < 4) w.Add($"only {HunterStarts.Count} HS_ points (spec 4)");
            foreach (var kv in Patrol) if (kv.Value.Count < 4) w.Add($"level {kv.Key}: only {kv.Value.Count} patrol points");
            if (Fuses.Count < 16) w.Add($"{Fuses.Count} FZ spots (spec 16)");
            int alarms = 0; foreach (var c in Cars) if (c.Alarm != null) alarms++;
            if (Cars.Count == 0) w.Add("no Cars/Car_nnn");
            else if (alarms == 0) w.Add("no car has an Alarm child");
            if (Hides.Count == 0) w.Add("no Hide/HD_nn (the hunter searches around noises only)");
            if (Stairs.Count == 0) w.Add("no Stairs/ST_* (no door noises)");
            return w;
        }

        public string Summary()
        {
            int pts = 0; foreach (var kv in Patrol) pts += kv.Value.Count;
            int alarms = 0; foreach (var c in Cars) if (c.Alarm != null) alarms++;
            return $"levels={LevelCount} spawns={Count(Spawns)} HS={HunterStarts.Count} PT={pts} FZ={Fuses.Count} panel={Panel != null} shutter={Shutter != null} cars={Cars.Count} (alarm {alarms}) ST={Stairs.Count} HD={Hides.Count} TH={Throwables.Count}";
        }

        static int Count(Transform[] a) { int n = 0; foreach (var t in a) if (t != null) n++; return n; }

        public static Transform Deep(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            foreach (Transform c in root) { var f = Deep(c, name); if (f != null) return f; }
            return null;
        }

        static List<Transform> Sorted(Transform t)
        {
            var l = new List<Transform>();
            foreach (Transform c in t) l.Add(c);
            l.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return l;
        }

        static List<Transform> AllNamed(Transform root, string prefix)
        {
            var l = new List<Transform>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t != root && t.name.StartsWith(prefix)) l.Add(t);
            l.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return l;
        }

        /// <summary>Car body box in the car root's space: colliders first (art: one BoxCollider on the root), else renderers.</summary>
        static Bounds LocalBounds(Transform car)
        {
            bool any = false;
            var b = new Bounds();
            void Add(Vector3 worldP)
            {
                var l = car.InverseTransformPoint(worldP);
                if (!any) { b = new Bounds(l, Vector3.zero); any = true; } else b.Encapsulate(l);
            }
            foreach (var bc in car.GetComponentsInChildren<BoxCollider>(true))
            {
                if (bc.isTrigger) continue;
                var t = bc.transform; var c = bc.center; var e = bc.size * 0.5f;
                for (int i = 0; i < 8; i++)
                    Add(t.TransformPoint(c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z)));
            }
            if (!any)
                foreach (var mf in car.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null) continue;
                    var mb = mf.sharedMesh.bounds; var t = mf.transform;
                    for (int i = 0; i < 8; i++)
                        Add(t.TransformPoint(mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
                }
            if (!any) b = new Bounds(new Vector3(0, 0.75f, 0), new Vector3(1.8f, 1.5f, 4.5f));
            return b;
        }
    }
}
