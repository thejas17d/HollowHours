using HollowHours.Net;
using HollowHours.Player;
using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>
    /// On the LOCAL player in the Car Park: the action button throws the held can/bottle when nothing else is in reach
    /// (the Interactor gets first claim on the button). Aim = the camera's aim direction.
    /// </summary>
    public class CarParkLocal : MonoBehaviour
    {
        public CarParkTrial trial;
        Interactor _interactor;
        PlayerMotor _motor;
        PlayerNetSync _me;

        void Awake()
        {
            _interactor = GetComponent<Interactor>();
            _motor = GetComponent<PlayerMotor>();
            _me = GetComponent<PlayerNetSync>();
        }

        void Update()
        {
            if (trial == null || _me == null || !_me.IsOwner) return;
            var hub = InputHub.Instance;
            if (hub == null || !hub.ActionPressed) return;
            if (trial.HeldItem(_me.OwnerClientId) < 0) return;
            if (_interactor != null && (_interactor.Current != null || _interactor.IsHolding)) return;
            if (_motor != null && _motor.Mode != MoveMode.Normal) return;
            var rig = CameraRig.Instance;
            var aim = rig != null && rig.MainCamera != null ? rig.AimForward : transform.forward;
            trial.LocalThrow(aim + Vector3.up * 0.12f);
        }
    }
}
