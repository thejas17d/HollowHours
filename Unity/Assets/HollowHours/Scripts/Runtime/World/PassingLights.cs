using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.World
{
    /// <summary>
    /// Uploads the world lamps nearest to the viewer (TrainWorld.ViewPoint) as shader globals so the train interior
    /// shaders can sweep their light across seats/floor through the window apertures (HHTrainCommon.hlsl).
    /// Cheap: at most ~30 live chunks x ~6 emitters scanned once per frame, 8 uploaded.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class PassingLights : MonoBehaviour
    {
        public WorldScroller scroller;
        public Texture2D windowMask;
        public float glassPlane = 1.435f, carLength = 20f, maskHeight = 2.5f;
        [Tooltip("Only lamps within this distance of the viewer (metres) are considered.")]
        public float maxDistance = 60f;
        public float intensityScale = 1f;

        const int Max = 8;
        readonly Vector4[] _pos = new Vector4[Max];
        readonly Vector4[] _col = new Vector4[Max];
        readonly float[] _d2 = new float[Max];
        static readonly int ID_Pos = Shader.PropertyToID("_HH_PL_Pos"), ID_Col = Shader.PropertyToID("_HH_PL_Col"),
            ID_Count = Shader.PropertyToID("_HH_PL_Count"), ID_WinParams = Shader.PropertyToID("_HH_WinParams"),
            ID_WinMask = Shader.PropertyToID("_HH_WinMask");

        void OnEnable()
        {
            Shader.SetGlobalVector(ID_WinParams, new Vector4(glassPlane, carLength, maskHeight, 0f));
            if (windowMask != null) Shader.SetGlobalTexture(ID_WinMask, windowMask);
            Shader.SetGlobalVectorArray(ID_Pos, _pos);
            Shader.SetGlobalVectorArray(ID_Col, _col);
            Shader.SetGlobalFloat(ID_Count, 0f);
        }

        void OnDisable() { Shader.SetGlobalFloat(ID_Count, 0f); }

        void LateUpdate() { UploadNow(); }

        /// <summary>Pick the nearest lamps to the viewer and upload them (called every frame; public for editor screenshots).</summary>
        public void UploadNow()
        {
            if (scroller == null) scroller = WorldScroller.Instance;
            int n = 0;
            if (scroller != null)
            {
                Vector3 v = TrainWorld.ViewPoint;
                float max2 = maxDistance * maxDistance;
                foreach (var c in scroller.Live)
                {
                    if (c == null || c.emitters == null) continue;
                    var tr = c.transform;
                    Vector3 o = tr.position;
                    // whole chunk too far? (chunks are 50 m long along z)
                    float dz = v.z - (o.z + c.length * 0.5f);
                    if (Mathf.Abs(dz) > maxDistance + c.length * 0.5f) continue;
                    for (int i = 0; i < c.emitters.Length; i++)
                    {
                        Vector4 e = c.emitters[i];
                        Vector3 p = o + new Vector3(e.x, e.y, e.z);
                        float d2 = (p - v).sqrMagnitude;
                        if (d2 > max2) continue;
                        // insertion into the sorted nearest-8 list
                        int slot = n < Max ? n++ : Max;
                        if (slot == Max) { if (d2 >= _d2[Max - 1]) continue; slot = Max - 1; }
                        while (slot > 0 && _d2[slot - 1] > d2)
                        {
                            _d2[slot] = _d2[slot - 1]; _pos[slot] = _pos[slot - 1]; _col[slot] = _col[slot - 1];
                            slot--;
                        }
                        float r = Mathf.Max(1f, e.w);
                        _d2[slot] = d2;
                        _pos[slot] = new Vector4(p.x, p.y, p.z, 1f / (r * r));
                        Color col = i < c.emitterColors.Length ? c.emitterColors[i] : Color.white;
                        _col[slot] = new Vector4(col.r, col.g, col.b, 0f) * intensityScale;
                    }
                }
            }
            for (int i = n; i < Max; i++) { _pos[i] = new Vector4(0, -1000, 0, 1); _col[i] = Vector4.zero; }
            Shader.SetGlobalVectorArray(ID_Pos, _pos);
            Shader.SetGlobalVectorArray(ID_Col, _col);
            Shader.SetGlobalFloat(ID_Count, n);
            Shader.SetGlobalVector(ID_WinParams, new Vector4(glassPlane, carLength, maskHeight, 0f));
            if (windowMask != null) Shader.SetGlobalTexture(ID_WinMask, windowMask);
        }
    }
}
