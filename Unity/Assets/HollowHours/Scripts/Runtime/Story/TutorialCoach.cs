using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.Player;
using UnityEngine;

namespace HollowHours.Story
{
    /// <summary>
    /// Teaching by doing (client-local, one player): one short nudge at a time, shown only when it is useful, ticked off the
    /// moment the player does it, never blocking anything. Order in the opening: move → look → camera (optional) → sprint;
    /// "pick it up" when the phone is in reach; "get low" while the figure's torch is on the alley. Jump and hold-to-use are
    /// taught where they matter (Last Train's gap and breaker). Finished lessons also mark the old first-time HUD hints as
    /// seen, so the trial does not repeat them.
    /// </summary>
    public class TutorialCoach
    {
        enum Lesson { None, Move, Look, Camera, Sprint, Interact, Crouch }

        StoryStage _stage;
        Lesson _cur = Lesson.None;
        bool _moveDone, _lookDone, _cameraDone, _sprintDone, _interactDone, _crouchDone, _crouchOffered;
        Vector3 _moveFrom;
        bool _moveFromSet;
        float _look, _shownAt, _sprintFor, _crouchFor, _completedAt = -10f;
        bool _hooked;

        public void Begin(StoryStage stage)
        {
            _stage = stage;
            if (!_hooked && CameraRig.Instance != null) { CameraRig.Instance.ModeChanged += OnCameraMode; _hooked = true; }
            Next();
        }

        public void Stop()
        {
            if (_hooked && CameraRig.Instance != null) CameraRig.Instance.ModeChanged -= OnCameraMode;
            _hooked = false;
            if (_cur != Lesson.None) StoryOverlay.Instance?.ClearCoach();
            _cur = Lesson.None;
            StoryState.CoachButton = -1;
        }

        void OnCameraMode(CameraMode m) { _cameraDone = true; MarkHint("camera"); if (_cur == Lesson.Camera) Complete(); }

        public void OfferCrouch()
        {
            if (_crouchDone || _crouchOffered) return;
            _crouchOffered = true;
            Show(Lesson.Crouch);
        }

        public void Done(string id)
        {
            if (id == "interact") { _interactDone = true; if (_cur == Lesson.Interact) Complete(); }
        }

        // ------------------------------------------------------------------ per frame (from StoryStage)
        public void Tick(StoryBeat beat)
        {
            if (_stage == null) return;
            var me = PlayerNetSync.Local;
            if (me == null) return;
            var hub = InputHub.Instance;
            var motor = me.Link.Motor;
            float dt = Time.deltaTime;

            if (!_moveFromSet) { _moveFrom = me.transform.position; _moveFromSet = true; }
            if (!_moveDone && (me.transform.position - _moveFrom).sqrMagnitude > 2.5f * 2.5f) { _moveDone = true; MarkHint("move"); if (_cur == Lesson.Move) Complete(); }
            if (!_lookDone && hub != null) { _look += Mathf.Abs(hub.LookDelta.x) + Mathf.Abs(hub.LookDelta.y); if (_look > 90f) { _lookDone = true; if (_cur == Lesson.Look) Complete(); } }
            if (!_sprintDone && motor != null)
            {
                var v = motor.Velocity; v.y = 0f;
                _sprintFor = v.magnitude > 4.3f ? _sprintFor + dt : 0f;
                if (_sprintFor > 0.5f) { _sprintDone = true; MarkHint("sprint"); if (_cur == Lesson.Sprint) Complete(); }
            }
            if (!_crouchDone && motor != null)
            {
                _crouchFor = motor.Crouching ? _crouchFor + dt : 0f;
                if (_crouchFor > 0.35f) { _crouchDone = true; MarkHint("crouch"); if (_cur == Lesson.Crouch) Complete(); }
            }
            if (beat != StoryBeat.Watcher && _cur == Lesson.Crouch && !_crouchDone) Dismiss();

            // the phone in reach outranks the rest
            if (!_interactDone && beat >= StoryBeat.Explore && beat < StoryBeat.Done && _cur != Lesson.Crouch)
            {
                bool near = (me.transform.position - _stage.PhonePosition).sqrMagnitude < 3.2f * 3.2f;
                if (StoryDirector.Instance != null && StoryDirector.Instance.PhoneRead.Value && !near) _interactDone = true;
                else if (near && _cur != Lesson.Interact) Show(Lesson.Interact);
            }
            if (_cur == Lesson.Interact && !_interactDone && (me.transform.position - _stage.PhonePosition).sqrMagnitude > 5f * 5f) Dismiss();

            // optional camera lesson: offered, then dropped after a while
            if (_cur == Lesson.Camera && Time.unscaledTime - _shownAt > 9f) { _cameraDone = true; Complete(silent: true); }

            if (_cur == Lesson.None && Time.unscaledTime - _completedAt > 1.3f) Next();
        }

        void Next()
        {
            if (StoryState.Cinematic) return;
            if (!_moveDone) Show(Lesson.Move);
            else if (!_lookDone) Show(Lesson.Look);
            else if (!_cameraDone) Show(Lesson.Camera);
            else if (!_sprintDone && (_stage == null || StoryDirector.Instance == null || StoryDirector.Instance.Beat.Value <= StoryBeat.Explore)) Show(Lesson.Sprint);
        }

        void Show(Lesson l)
        {
            _cur = l; _shownAt = Time.unscaledTime;
            var o = StoryOverlay.Ensure();
            bool pc = InputHub.Instance != null && InputHub.Instance.Scheme == InputScheme.KeyboardMouse;
            bool pad = InputHub.Instance != null && InputHub.Instance.Scheme == InputScheme.Gamepad;
            switch (l)
            {
                case Lesson.Move:
                    o.Coach("move", pc ? "W A S D" : pad ? "L" : "左スティック", "歩く", pc ? "Walk with W A S D." : pad ? "Walk with the left stick." : "Walk: drag anywhere on the left half.");
                    StoryState.CoachButton = -1; break;
                case Lesson.Look:
                    o.Coach("look", pc ? "マウス" : pad ? "R" : "右側", "見回す", pc ? "Look around with the mouse." : pad ? "Look around with the right stick." : "Look around: drag on the right half.");
                    StoryState.CoachButton = -1; break;
                case Lesson.Camera:
                    o.Coach("camera", pc ? "V" : "カメラ", "自分の目で見る", pc ? "V switches first / third person." : "The camera button switches first / third person.");
                    StoryState.CoachButton = (int)TouchButton.Camera; break;
                case Lesson.Sprint:
                    o.Coach("sprint", pc ? "Shift" : pad ? "L 押込" : "端まで", "走る", pc ? "Hold Shift to run." : pad ? "Click the left stick to run." : "Push the stick to the edge to run.");
                    StoryState.CoachButton = -1; break;
                case Lesson.Interact:
                    o.Coach("interact", pc ? "E" : pad ? "X" : "アクション", "拾う", pc ? "Press E to pick it up." : "Tap the action button to pick it up.");
                    StoryState.CoachButton = (int)TouchButton.Action; break;
                case Lesson.Crouch:
                    o.Coach("crouch", pc ? "C" : "しゃがむ", "光から外れろ — しゃがめ", pc ? "Get low: press C." : "Get low: tap the crouch button.");
                    StoryState.CoachButton = (int)TouchButton.Crouch; break;
            }
            NetLog.Event("story", $"coach: {l}");
        }

        void Complete(bool silent = false)
        {
            var id = Id(_cur);
            if (!silent) StoryOverlay.Instance?.CoachDone(id); else StoryOverlay.Instance?.ClearCoach();
            if (!silent) NetLog.Event("story", $"coach done: {_cur}");
            if (_cur == Lesson.Camera && !silent) MarkHint("camera");
            _cur = Lesson.None;
            _completedAt = Time.unscaledTime;
            StoryState.CoachButton = -1;
        }

        void Dismiss()
        {
            StoryOverlay.Instance?.ClearCoach();
            _cur = Lesson.None;
            StoryState.CoachButton = -1;
        }

        static string Id(Lesson l) => l.ToString().ToLowerInvariant();

        /// <summary>The trial's first-time HUD hints (GameHUD.Hint ids) are now known: don't show them again.</summary>
        static void MarkHint(string id) => SaveSystem.FirstTime("hint." + id);
    }
}
