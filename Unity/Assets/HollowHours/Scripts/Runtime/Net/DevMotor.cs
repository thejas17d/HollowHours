using UnityEngine;
using UnityEngine.InputSystem;

namespace HollowHours.Net
{
    /// <summary>
    /// PLACEHOLDER (net-owned) used only while the player owner's PlayerRoot prefab does not exist:
    /// a capsule walker with keyboard/mouse so the net flow and the trial can be developed and smoke-tested.
    /// WASD move, mouse look (hold right button), Shift sprint, C crouch, Space jump, E = context action (DevInteractor).
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class DevMotor : MonoBehaviour
    {
        public static bool InputEnabled = true;

        public float walk = 1.4f, run = 3.2f, sprint = 5.2f, crawl = 0.6f, jumpSpeed = 4.2f, gravity = 18f;

        public bool IsLocallyControlled { get; set; }
        public NetMoveMode Mode { get; set; }
        public Vector3 Velocity { get; private set; }
        public bool Grounded { get; private set; } = true;
        public bool Crouching { get; private set; }
        /// <summary>Scripted input (NetBot): world-space desired planar velocity and a jump request.</summary>
        [System.NonSerialized] public Vector3? ScriptedMove;
        public bool ScriptedJump;

        CharacterController _cc;
        float _vy, _yaw;
        Transform _body;

        void Awake()
        {
            _cc = GetComponent<CharacterController>();
            _yaw = transform.eulerAngles.y;
            _body = transform.Find("Body");
        }

        void Update()
        {
            if (!IsLocallyControlled || _cc == null || !_cc.enabled) return;
            float dt = Time.deltaTime;
            Vector3 wish = Vector3.zero;
            bool sprintHeld = false, jump = false;

            if (ScriptedMove.HasValue)
            {
                wish = ScriptedMove.Value;
                jump = ScriptedJump; ScriptedJump = false;
            }
            else if (InputEnabled)
            {
                var kb = Keyboard.current; var mouse = Mouse.current;
                if (mouse != null && mouse.rightButton.isPressed) _yaw += mouse.delta.ReadValue().x * 0.15f;
                Vector2 m = Vector2.zero;
                if (kb != null)
                {
                    if (kb.wKey.isPressed) m.y += 1; if (kb.sKey.isPressed) m.y -= 1;
                    if (kb.dKey.isPressed) m.x += 1; if (kb.aKey.isPressed) m.x -= 1;
                    if (kb.qKey.isPressed) _yaw -= 120f * dt;
                    if (kb.rKey.isPressed) _yaw += 120f * dt;
                    sprintHeld = kb.leftShiftKey.isPressed;
                    if (kb.cKey.wasPressedThisFrame) Crouching = !Crouching;
                    jump = kb.spaceKey.wasPressedThisFrame;
                }
                var rot = Quaternion.Euler(0, _yaw, 0);
                float speed = Mode == NetMoveMode.Downed ? crawl : Crouching ? walk * 0.85f : sprintHeld ? sprint : run;
                wish = rot * new Vector3(m.x, 0, m.y).normalized * speed;
                transform.rotation = rot;
            }

            if (Mode == NetMoveMode.Busy || Mode == NetMoveMode.Disabled) wish = Vector3.zero;
            if (Mode == NetMoveMode.Downed) { wish = Vector3.ClampMagnitude(wish, crawl); jump = false; }

            Grounded = _cc.isGrounded;
            if (Grounded && _vy < 0) _vy = -2f;
            if (Grounded && jump) _vy = jumpSpeed;
            _vy -= gravity * dt;
            var before = transform.position;
            _cc.Move((wish + Vector3.up * _vy) * dt);
            Velocity = dt > 0 ? (transform.position - before) / dt : Vector3.zero;
            if (wish.sqrMagnitude > 0.01f && ScriptedMove.HasValue)
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(new Vector3(wish.x, 0, wish.z)), dt * 8f);
        }

        public void SetVitalsPose(bool downed, bool dead)
        {
            if (_body == null) _body = transform.Find("Body");
            if (_body == null) return;
            _body.localRotation = (downed || dead) ? Quaternion.Euler(90, 0, 0) : Quaternion.identity;
            _body.localPosition = (downed || dead) ? new Vector3(0, 0.3f, 0) : new Vector3(0, 0.9f, 0);
        }

        static readonly Color[] Tints =
        {
            new Color(0.75f, 0.73f, 0.70f), new Color(0.55f, 0.62f, 0.72f), new Color(0.70f, 0.55f, 0.50f),
            new Color(0.52f, 0.66f, 0.56f), new Color(0.68f, 0.62f, 0.45f), new Color(0.60f, 0.52f, 0.68f),
        };

        /// <summary>Placeholder "survivor": tint the capsule.</summary>
        public static void ApplySurvivorTint(GameObject root, int index)
        {
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mpb = new MaterialPropertyBlock();
                r.GetPropertyBlock(mpb);
                var c = Tints[((index % Tints.Length) + Tints.Length) % Tints.Length];
                mpb.SetColor("_BaseColor", c); mpb.SetColor("_Color", c);
                r.SetPropertyBlock(mpb);
            }
        }
    }
}
