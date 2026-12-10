using HollowHours.Player;
using UnityEngine;

namespace HollowHours.AI
{
    /// <summary>Whoever forwards the local player's noise to the server (the trial implements it with ServerRpcs).</summary>
    public interface INoiseRelay
    {
        /// <param name="level">footstep: 0 walk, 1 run, 2 sprint; landing: impact 0..255</param>
        void SendStep(bool landing, byte level);
        void SendStance(bool crouch);
    }

    public static class NoiseRelay
    {
        public static INoiseRelay Current;
    }

    /// <summary>
    /// On the LOCAL player only (added by the trial). Turns PlayerMotor footstep/landing events into compact reports:
    /// crouch and crawl steps are silent and never sent; audible steps are batched (the loudest step per 0.3 s window),
    /// landings go at once; stance is sent only when it changes (debounced). The server validates everything.
    /// </summary>
    [DisallowMultipleComponent]
    public class NoiseReporter : MonoBehaviour
    {
        public float batchSeconds = 0.3f;
        public float stanceDebounce = 0.2f;

        PlayerMotor _motor;
        int _pending = -1;
        float _lastSend = -10f;
        bool _sentCrouch, _stanceInit;
        float _stanceChangedAt;
        bool _candidateCrouch;
        public int Sent { get; private set; }

        void OnEnable()
        {
            _motor = GetComponent<PlayerMotor>();
            if (_motor != null) _motor.Footstep += OnStep;
        }

        void OnDisable()
        {
            if (_motor != null) _motor.Footstep -= OnStep;
        }

        void OnStep(FootstepInfo f)
        {
            if (_motor == null || !_motor.IsLocallyControlled) return;
            var relay = NoiseRelay.Current;
            if (relay == null) return;
            if (f.IsLanding)
            {
                byte impact = (byte)Mathf.Clamp(Mathf.RoundToInt((f.Intensity - 0.4f) / 0.6f * 255f), 0, 255);
                relay.SendStep(true, impact);
                Sent++;
                _lastSend = Time.time;
                return;
            }
            if (_motor.Mode == MoveMode.Downed || _motor.Crouching) return; // silent
            int level = _motor.Sprinting ? 2 : _motor.PlanarSpeed > 2.3f ? 1 : 0;
            if (level > _pending) _pending = level;
        }

        void Update()
        {
            var relay = NoiseRelay.Current;
            if (relay == null || _motor == null || !_motor.IsLocallyControlled) return;
            if (_pending >= 0 && Time.time - _lastSend >= batchSeconds)
            {
                relay.SendStep(false, (byte)_pending);
                Sent++;
                _pending = -1;
                _lastSend = Time.time;
            }
            bool crouch = _motor.Crouching && _motor.Mode == MoveMode.Normal;
            if (!_stanceInit) { _stanceInit = true; _sentCrouch = !crouch; _candidateCrouch = crouch; _stanceChangedAt = -10f; }
            if (crouch != _candidateCrouch) { _candidateCrouch = crouch; _stanceChangedAt = Time.time; }
            if (_candidateCrouch != _sentCrouch && Time.time - _stanceChangedAt >= stanceDebounce)
            {
                _sentCrouch = _candidateCrouch;
                relay.SendStance(_sentCrouch);
                Sent++;
            }
        }
    }
}
