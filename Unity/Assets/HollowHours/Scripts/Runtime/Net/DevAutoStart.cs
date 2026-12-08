using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Net
{
    /// <summary>
    /// When a gameplay scene is played without the Title flow (editor Play, or a dev build that starts in it),
    /// create Systems and start a solo host so the scene is testable on its own (docs/ARCHITECTURE.md).
    /// </summary>
    [DefaultExecutionOrder(-400)]
    public class DevAutoStart : MonoBehaviour
    {
        public GameObject systemsPrefab;
        bool _start;

        void Awake()
        {
            var nm = NetworkManager.Singleton;
            if (nm != null && nm.IsListening) return; // came through the Title / lobby
            if (SystemsRoot.Ensure(systemsPrefab) == null) return;
            _start = true;
        }

        void Start()
        {
            if (!_start) return;
            var nm = NetworkManager.Singleton;
            if (nm == null || nm.IsListening || SessionService.Instance == null) return;
            NetLog.Event("session", $"DevAutoStart: solo host in '{gameObject.scene.name}'");
            SessionService.Instance.StartSolo();
        }
    }
}
