// Hollow Hours — footsteps, jumps, landings, crawl, cloth (owner: audio).
// AudioDirector adds this component at runtime to every object with a PlayerMotor (local and remote players);
// it only listens to PlayerMotor's public events, nothing in the player code is changed.
using HollowHours.Core;
using HollowHours.Player;
using UnityEngine;

namespace HollowHours.Audio
{
    [DisallowMultipleComponent]
    public class FootstepAudio : MonoBehaviour
    {
        PlayerMotor _motor;
        Interactor _interactor;
        bool _landStepThisFrame;
        float _pendingLand = -1f, _lastImpact;
        LandKind _landKind = LandKind.Soft; float _landKindAge = 9f;
        bool _wasGrounded = true, _wasCrouch;
        float _air;
        int _step;

        void OnEnable()
        {
            _motor = GetComponent<PlayerMotor>();
            _interactor = GetComponent<Interactor>();
            if (_motor == null) { enabled = false; return; }
            _motor.Footstep += OnFootstep;
            _motor.Landed += OnLanded;
            _motor.LandedInfo += OnLandedInfo;
            _motor.Jumped += OnJumped;
            if (_interactor != null) _interactor.Interacted += OnInteracted;
        }

        void OnDisable()
        {
            if (_motor != null) { _motor.Footstep -= OnFootstep; _motor.Landed -= OnLanded; _motor.LandedInfo -= OnLandedInfo; _motor.Jumped -= OnJumped; }
            if (_interactor != null) _interactor.Interacted -= OnInteracted;
        }

        bool Local => _motor != null && _motor.IsLocallyControlled;

        void OnFootstep(FootstepInfo info)
        {
            var d = AudioDirector.Instance; if (d == null) return;
            if (info.IsLanding) _landStepThisFrame = true;
            bool downed = _motor.Mode == MoveMode.Downed;
            string surface = downed ? "crawl" : SurfaceResolver.Resolve(info.Surface, info.Position);
            PlayStep(d, info.Position, info.Intensity, surface, Local, info.IsLanding);
            // cloth: every step when running, every other step when walking, not while crawling (the crawl clip has it)
            _step++;
            if (!downed && (info.Intensity > 0.55f || (_step & 1) == 0))
                Shot(d, "cloth", info.Position + Vector3.up * 1.0f, 0.12f + 0.25f * info.Intensity, Local);
            if (info.IsLanding)
            {
                // PlayerMotor's own classification (LandedInfo.Kind, the same the animation uses) when it is fresh;
                // else a real drop (touchdown faster than 7 m/s) gets the heavy landing with a knee/gear thump
                bool fresh = _landKindAge < 0.2f;
                bool heavy = (fresh ? _landKind == LandKind.Heavy : Mathf.Max(_lastImpact, _pendingLand) > 7f) && d.Library.Bank("land_heavy") != null;
                bool roll = fresh && _landKind == LandKind.Roll;
                Shot(d, heavy ? "land_heavy" : "land", info.Position, (roll ? 0.25f : 0.35f) + 0.6f * info.Intensity, Local);
                if (roll)
                {
                    // a roll: shoe scuffs + the body over the ground + jacket
                    Shot(d, "slide", info.Position, 0.55f, Local);
                    Shot(d, "cloth", info.Position + Vector3.up * 0.5f, 0.6f, Local);
                }
            }
        }

        /// <summary>Shared by the director's public Footstep() for non-player walkers.</summary>
        internal static void PlayStep(AudioDirector d, Vector3 pos, float intensity, string surface, bool local, bool landing)
        {
            if (d.Library == null) return;
            string id;
            if (surface == "crawl") id = "crawl";
            else
            {
                bool hard = landing || intensity > 0.62f;
                id = $"fs_{surface}_{(hard ? "hard" : "soft")}";
                if (d.Library.Bank(id) == null) id = $"fs_concrete_{(hard ? "hard" : "soft")}";
            }
            var bank = d.Library.Bank(id);
            if (bank == null) return;
            float vol = bank.volume * Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(intensity)) * Random.Range(0.85f, 1f) * (landing ? 1.15f : 1f);
            float pitch = Random.Range(bank.pitch.x, bank.pitch.y) * Mathf.Lerp(0.97f, 1.03f, intensity);
            d.PlayClip(bank.Pick(), AudioBus.SFX, pos, vol, pitch, SpatialFor(local), local ? 4.5f : 1.8f, 28f, priority: local ? 90 : 120);
        }

        /// <summary>Own steps: mostly centred (listener is the camera 3–4 m behind in TPP, in the head in FPP);
        /// other players: fully 3D.</summary>
        static float SpatialFor(bool local)
        {
            if (!local) return 1f;
            return GameSettings.Camera == CameraMode.FirstPerson ? 0.25f : 0.6f;
        }

        static void Shot(AudioDirector d, string id, Vector3 pos, float vol, bool local)
        {
            var bank = d.Library != null ? d.Library.Bank(id) : null;
            if (bank == null) return;
            d.PlayClip(bank.Pick(), AudioBus.SFX, pos, vol * bank.volume, Random.Range(bank.pitch.x, bank.pitch.y), SpatialFor(local), local ? 4.5f : 1.5f, 20f, priority: local ? 100 : 130);
        }

        void OnLanded(float impact) { _pendingLand = impact; _lastImpact = impact; }
        void OnLandedInfo(LandInfo li) { _landKind = li.Kind; _landKindAge = 0f; }

        void OnJumped()
        {
            var d = AudioDirector.Instance; if (d == null) return;
            Shot(d, "jump", transform.position + Vector3.up * 0.3f, 0.8f, Local);
        }

        void OnInteracted(IInteractable it)
        {
            if (!Local || it == null || it.HoldSeconds <= 0f) return;
            AudioDirector.Play2D("ui_hold_done", 0.7f);
        }

        void LateUpdate()
        {
            var d = AudioDirector.Instance;
            if (d == null || _motor == null) return;
            // a short hop: PlayerMotor raises Landed but no landing footstep -> a soft step
            if (_pendingLand >= 0f && !_landStepThisFrame)
                PlayStep(d, transform.position, Mathf.Clamp01(_pendingLand / 8f) * 0.4f + 0.3f, SurfaceResolver.Resolve(GroundBelow(), transform.position), Local, false);
            _pendingLand = -1f; _landStepThisFrame = false; _lastImpact = Mathf.MoveTowards(_lastImpact, 0f, 40f * Time.deltaTime);
            _landKindAge += Time.deltaTime;

            if (!Local)
            {
                // remote copies don't raise Jumped/Landed: detect from Grounded + velocity
                bool g = _motor.Grounded;
                if (!g) _air += Time.deltaTime;
                if (_wasGrounded && !g && _motor.Velocity.y > 1.5f) Shot(d, "jump", transform.position, 0.7f, false);
                if (!_wasGrounded && g && _air > 0.25f)
                {
                    PlayStep(d, transform.position, 0.8f, SurfaceResolver.Resolve(GroundBelow(), transform.position), false, true);
                    Shot(d, "land", transform.position, 0.7f, false);
                }
                if (g) _air = 0f;
                _wasGrounded = g;
            }
            bool c = _motor.Crouching;
            if (c != _wasCrouch) { _wasCrouch = c; Shot(d, "cloth", transform.position + Vector3.up * 0.8f, 0.35f, Local); }
        }

        Collider GroundBelow()
        {
            return Physics.Raycast(transform.position + Vector3.up * 0.3f, Vector3.down, out var h, 0.8f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? h.collider : null;
        }
    }
}
