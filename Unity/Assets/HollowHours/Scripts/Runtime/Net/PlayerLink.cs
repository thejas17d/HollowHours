using System;
using System.Collections.Generic;
using System.Reflection;
using HollowHours.Character;
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Net
{
    /// <summary>
    /// The one place where net code talks to the player owner's API (HollowHours.Player.*, docs/ARCHITECTURE.md).
    /// The player owner builds in parallel, so the types are bound by name at runtime; when they are missing
    /// the net placeholders (DevMotor / DevCameraRig / DevInteractor in this folder) are used instead.
    /// link.xml in this folder keeps the bound members in IL2CPP builds.
    /// </summary>
    public static class Refl
    {
        static readonly Dictionary<string, Type> _types = new Dictionary<string, Type>();
        static readonly Dictionary<(Type, string), MemberInfo> _members = new Dictionary<(Type, string), MemberInfo>();
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        public static Type T(string fullName)
        {
            if (_types.TryGetValue(fullName, out var t)) return t;
            // all game code compiles into Assembly-CSharp (no .asmdef files, docs/ARCHITECTURE.md)
            t = Type.GetType(fullName + ", Assembly-CSharp", false);
            _types[fullName] = t;
            return t;
        }

        static MemberInfo M(Type t, string name, int argc = -1)
        {
            if (t == null) return null;
            var key = (t, argc < 0 ? name : name + "/" + argc);
            if (_members.TryGetValue(key, out var m)) return m;
            if (argc >= 0)
            {
                foreach (var mi in t.GetMethods(All))
                    if (mi.Name == name && mi.GetParameters().Length == argc) { m = mi; break; }
            }
            else m = (MemberInfo)t.GetProperty(name, All) ?? t.GetField(name, All);
            _members[key] = m;
            return m;
        }

        public static object Get(object o, string name, Type staticType = null)
        {
            var t = staticType ?? o?.GetType();
            var m = M(t, name);
            try
            {
                if (m is PropertyInfo p) return p.GetValue(o);
                if (m is FieldInfo f) return f.GetValue(o);
            }
            catch (Exception e) { NetLog.Warn($"Refl.Get {t?.Name}.{name}: {e.InnerException?.Message ?? e.Message}"); }
            return null;
        }

        public static bool Set(object o, string name, object v)
        {
            if (o == null) return false;
            var m = M(o.GetType(), name);
            try
            {
                if (m is PropertyInfo p && p.CanWrite) { p.SetValue(o, v); return true; }
                if (m is FieldInfo f) { f.SetValue(o, v); return true; }
            }
            catch (Exception e) { NetLog.Warn($"Refl.Set {o.GetType().Name}.{name}: {e.InnerException?.Message ?? e.Message}"); }
            return false;
        }

        public static object Call(object o, string name, params object[] args)
        {
            if (o == null) return null;
            return CallOn(o.GetType(), o, name, args);
        }

        public static object CallStatic(Type t, string name, params object[] args) => CallOn(t, null, name, args);

        static object CallOn(Type t, object o, string name, object[] args)
        {
            var m = M(t, name, args.Length) as MethodInfo;
            if (m == null) return null;
            try
            {
                var ps = m.GetParameters();
                for (int i = 0; i < args.Length; i++)
                    if (args[i] != null && ps[i].ParameterType.IsEnum && !(args[i].GetType() == ps[i].ParameterType))
                        args[i] = Enum.ToObject(ps[i].ParameterType, Convert.ToInt32(args[i]));
                return m.Invoke(o, args);
            }
            catch (Exception e) { NetLog.Warn($"Refl.Call {t.Name}.{name}: {e.InnerException?.Message ?? e.Message}"); }
            return null;
        }

        public static bool AddStaticEvent(Type t, string evt, Action handler)
        {
            var e = t?.GetEvent(evt, BindingFlags.Public | BindingFlags.Static);
            if (e == null) return false;
            try { e.AddEventHandler(null, Delegate.CreateDelegate(e.EventHandlerType, handler.Target, handler.Method)); return true; }
            catch (Exception ex) { NetLog.Warn($"event {t.Name}.{evt}: {ex.Message}"); return false; }
        }

        public static bool RemoveStaticEvent(Type t, string evt, Action handler)
        {
            var e = t?.GetEvent(evt, BindingFlags.Public | BindingFlags.Static);
            if (e == null) return false;
            try { e.RemoveEventHandler(null, Delegate.CreateDelegate(e.EventHandlerType, handler.Target, handler.Method)); return true; }
            catch { return false; }
        }
    }

    /// <summary>Names of the player owner's types (contract).</summary>
    public static class PlayerTypes
    {
        public static Type Motor => Refl.T("HollowHours.Player.PlayerMotor");
        public static Type AnimDriver => Refl.T("HollowHours.Player.PlayerAnimatorDriver");
        public static Type Avatar => Refl.T("HollowHours.Player.PlayerAvatar");
        public static Type Interactor => Refl.T("HollowHours.Player.Interactor");
        public static Type CameraRig => Refl.T("HollowHours.Player.CameraRig");
        public static Type InputHub => Refl.T("HollowHours.Player.InputHub");
        public static Type MoveMode => Refl.T("HollowHours.Player.MoveMode");
        public static Type PauseMenuEvents => Refl.T("HollowHours.UI.PauseMenuEvents");
        public static bool Available => Motor != null;
    }

    public enum NetMoveMode { Normal = 0, Downed = 1, Busy = 2, Disabled = 3 }

    /// <summary>Per-player adapter: the player owner's components when present, else the net placeholders.
    /// REVIEW G1: everything compiles into Assembly-CSharp, so the player API is called directly (typed, no reflection,
    /// no per-frame allocations). The names are the ARCHITECTURE.md contract.</summary>
    public sealed class PlayerLink
    {
        readonly GameObject _root;
        HollowHours.Player.PlayerMotor _motor;
        HollowHours.Player.PlayerAnimatorDriver _anim;
        HollowHours.Player.PlayerAvatar _avatar;
        HollowHours.Player.Interactor _interactor;
        DevMotor _dev;
        DevInteractor _devInteractor;
        CharacterController _cc;

        public PlayerLink(GameObject root)
        {
            _root = root;
            Bind();
        }

        void Bind()
        {
            _motor = _root.GetComponent<HollowHours.Player.PlayerMotor>();
            _anim = _root.GetComponent<HollowHours.Player.PlayerAnimatorDriver>();
            _avatar = _root.GetComponent<HollowHours.Player.PlayerAvatar>();
            _interactor = _root.GetComponent<HollowHours.Player.Interactor>();
            _dev = _root.GetComponent<DevMotor>();
            _devInteractor = _root.GetComponent<DevInteractor>();
            _cc = _root.GetComponent<CharacterController>();
        }

        public bool UsesPlayerApi => _motor != null;
        public CharacterController Controller => _cc != null ? _cc : (_cc = _root.GetComponent<CharacterController>());
        public HollowHours.Player.PlayerMotor Motor => _motor;
        public HollowHours.Player.PlayerAnimatorDriver AnimDriver => _anim;

        public bool LocallyControlled
        {
            set
            {
                if (_motor != null) _motor.IsLocallyControlled = value;
                if (_dev != null) _dev.IsLocallyControlled = value;
                if (_interactor != null) _interactor.enabled = value;
                if (_devInteractor != null) _devInteractor.enabled = value;
            }
        }

        public void SetMode(NetMoveMode mode)
        {
            if (_motor != null) _motor.Mode = (HollowHours.Player.MoveMode)(int)mode;
            if (_dev != null) _dev.Mode = mode;
        }

        public Vector3 Velocity => _motor != null ? _motor.Velocity : _dev != null ? _dev.Velocity : Vector3.zero;
        public bool Grounded => _motor != null ? _motor.Grounded : _dev == null || _dev.Grounded;
        public bool Crouching => _motor != null ? _motor.Crouching : _dev != null && _dev.Crouching;

        public void Teleport(Vector3 pos, Quaternion rot)
        {
            if (_motor != null) { _motor.Teleport(pos, rot); return; }
            var cc = Controller;
            bool was = cc != null && cc.enabled;
            if (cc != null) cc.enabled = false;
            _root.transform.SetPositionAndRotation(pos, rot);
            if (cc != null) cc.enabled = was;
        }

        public void ApplyRemote(Vector3 localVelocity, bool grounded, bool crouch)
        {
            if (_anim != null) _anim.ApplyRemote(localVelocity, grounded, crouch);
        }

        public void SetVitals(bool downed, bool dead)
        {
            if (_anim != null) _anim.SetVitals(downed, dead);
            if (_dev != null) _dev.SetVitalsPose(downed, dead);
        }

        public void PlayInteract(InteractAnim a)
        {
            if (_anim != null) _anim.PlayInteract(a);
        }

        public void SetReviving(bool on)
        {
            if (_anim != null) _anim.SetReviving(on);
        }

        public void SetSurvivor(int index)
        {
            if (_avatar != null) { _avatar.SetSurvivor(index); return; }
            DevMotor.ApplySurvivorTint(_root, index);
        }

        public CharacterVisuals Visuals => _avatar != null && _avatar.Visuals != null ? _avatar.Visuals : _root.GetComponentInChildren<CharacterVisuals>(true);

        /// <summary>Show/hide the body (Shade). Placeholder capsules are hidden through their renderers.</summary>
        public void SetVisible(bool visible)
        {
            var v = Visuals;
            if (v != null) { v.SetVisible(visible); return; }
            foreach (var r in _root.GetComponentsInChildren<Renderer>(true)) r.enabled = visible;
        }

        public IInteractable CurrentInteractable
        {
            get
            {
                if (_interactor != null) return _interactor.Current;
                return _devInteractor != null ? _devInteractor.Current : null;
            }
        }
    }

    /// <summary>Systems-level player singletons: CameraRig / InputHub / pause menu, or the net placeholders (typed, REVIEW G1).</summary>
    public static class RigLink
    {
        static HollowHours.Player.CameraRig PlayerRig => HollowHours.Player.CameraRig.Instance;

        public static bool HasPlayerRig => PlayerRig != null;

        public static Camera MainCamera
        {
            get
            {
                var r = PlayerRig;
                if (r != null && r.MainCamera != null) return r.MainCamera;
                if (DevCameraRig.Instance != null) return DevCameraRig.Instance.MainCamera;
                return Camera.main;
            }
        }

        public static void AttachLocalPlayer(Transform playerRoot)
        {
            var r = PlayerRig;
            if (r != null) r.AttachLocalPlayer(playerRoot);
            else if (DevCameraRig.Instance != null) DevCameraRig.Instance.AttachLocalPlayer(playerRoot);
        }

        public static void Detach()
        {
            var r = PlayerRig;
            if (r != null) r.Detach();
            else if (DevCameraRig.Instance != null) DevCameraRig.Instance.Detach();
        }

        public static void Spectate(Transform target)
        {
            var r = PlayerRig;
            if (r != null) r.Spectate(target);
            else if (DevCameraRig.Instance != null) DevCameraRig.Instance.Spectate(target);
        }

        public static void Shake(float amplitude, float seconds)
        {
            var r = PlayerRig;
            if (r != null) r.Shake(amplitude, seconds);
            else if (DevCameraRig.Instance != null) DevCameraRig.Instance.Shake(amplitude, seconds);
        }

        /// <summary>Enable/disable the rig's camera rendering (Title uses its own camera).</summary>
        public static void SetCameraEnabled(bool on)
        {
            var c = MainCamera;
            if (c != null) c.enabled = on;
        }

        public static bool InputEnabled
        {
            set
            {
                var hub = HollowHours.Player.InputHub.Instance;
                if (hub != null) hub.Enabled = value;
                DevMotor.InputEnabled = value;
            }
        }

        /// <summary>The player's pause menu "Leave" (HollowHours.UI.PauseMenuEvents.LeaveRequested).</summary>
        public static bool HookLeave(Action handler) { HollowHours.UI.PauseMenuEvents.LeaveRequested += handler; return true; }
        public static void UnhookLeave(Action handler) { HollowHours.UI.PauseMenuEvents.LeaveRequested -= handler; }
        public static bool HasPauseMenu => true;
    }
}
