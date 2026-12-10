using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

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
            // REVIEW R1: the Title loads this scene additively as a backdrop; never start a host from there.
            if (TitleScreen.IsBackdrop(gameObject.scene)) { enabled = false; return; }
            var nm = NetworkManager.Singleton;
            if (nm != null && nm.IsListening) return; // came through the Title / lobby
            if (SystemsRoot.Ensure(systemsPrefab) == null) return;
            _start = true;
        }

        void Start()
        {
            if (!_start) return;
            if (gameObject.scene != SceneManager.GetActiveScene()) { enabled = false; return; } // additive: not ours to start
            var nm = NetworkManager.Singleton;
            if (nm == null || nm.IsListening || SessionService.Instance == null) return;
            NetLog.Event("session", $"DevAutoStart: solo host in '{gameObject.scene.name}'");
            SessionService.Instance.StartSolo();
        }
    }
}
