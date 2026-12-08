// First-person walker for the City Test.
// Phone: left half of the screen = floating joystick (drag to move), right half = drag to look.
// PC (testing only): WASD / arrows to move, hold right mouse button to look, Shift to run.
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.EnhancedTouch;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;
#endif

namespace HollowHours
{
    [RequireComponent(typeof(CharacterController))]
    public class MobileFirstPersonController : MonoBehaviour
    {
        public float walkSpeed = 1.6f, runSpeed = 3.2f, lookSensitivity = 0.12f, mouseSensitivity = 0.15f;
        public float bobAmount = 0.035f, bobFrequency = 1.9f;

        CharacterController cc;
        Transform cam;
        float pitch, yVel, bobT;
        Vector3 camBase;
        int moveFinger = -1, lookFinger = -1;
        Vector2 moveOrigin, moveVec, lastLook;

        void Awake()
        {
            cc = GetComponent<CharacterController>();
            cam = GetComponentInChildren<Camera>().transform;
            camBase = cam.localPosition;
            Application.targetFrameRate = 30;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
#if ENABLE_INPUT_SYSTEM
            EnhancedTouchSupport.Enable();
#endif
        }

        void Update()
        {
            Vector2 move = Vector2.zero, look = Vector2.zero;
            bool run = false;
#if ENABLE_INPUT_SYSTEM
            foreach (var t in Touch.activeTouches)
            {
                int id = t.touchId;
                var p = t.screenPosition;
                if (t.phase == UnityEngine.InputSystem.TouchPhase.Began)
                {
                    if (p.x < Screen.width * 0.5f && moveFinger < 0) { moveFinger = id; moveOrigin = p; }
                    else if (lookFinger < 0) { lookFinger = id; lastLook = p; }
                }
                if (id == moveFinger)
                {
                    var d = (p - moveOrigin) / (Screen.height * 0.12f);
                    moveVec = Vector2.ClampMagnitude(d, 1f);
                    if (t.phase == UnityEngine.InputSystem.TouchPhase.Ended || t.phase == UnityEngine.InputSystem.TouchPhase.Canceled) { moveFinger = -1; moveVec = Vector2.zero; }
                }
                if (id == lookFinger)
                {
                    look += (p - lastLook) * lookSensitivity * (1080f / Screen.height);
                    lastLook = p;
                    if (t.phase == UnityEngine.InputSystem.TouchPhase.Ended || t.phase == UnityEngine.InputSystem.TouchPhase.Canceled) lookFinger = -1;
                }
            }
            move = moveVec;
            run = moveVec.magnitude > 0.92f;
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) move.y += 1;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) move.y -= 1;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) move.x += 1;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) move.x -= 1;
                run |= kb.leftShiftKey.isPressed;
            }
            var mouse = Mouse.current;
            if (mouse != null && mouse.rightButton.isPressed) look += mouse.delta.ReadValue() * mouseSensitivity * 2f;
#else
            for (int i = 0; i < Input.touchCount; i++)
            {
                var t = Input.GetTouch(i);
                if (t.phase == TouchPhase.Began)
                {
                    if (t.position.x < Screen.width * 0.5f && moveFinger < 0) { moveFinger = t.fingerId; moveOrigin = t.position; }
                    else if (lookFinger < 0) { lookFinger = t.fingerId; lastLook = t.position; }
                }
                if (t.fingerId == moveFinger)
                {
                    moveVec = Vector2.ClampMagnitude((t.position - moveOrigin) / (Screen.height * 0.12f), 1f);
                    if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) { moveFinger = -1; moveVec = Vector2.zero; }
                }
                if (t.fingerId == lookFinger)
                {
                    look += (t.position - lastLook) * lookSensitivity * (1080f / Screen.height);
                    lastLook = t.position;
                    if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) lookFinger = -1;
                }
            }
            move = moveVec + new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
            run = moveVec.magnitude > 0.92f || Input.GetKey(KeyCode.LeftShift);
            if (Input.GetMouseButton(1)) look += new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")) * 3f;
#endif
            move = Vector2.ClampMagnitude(move, 1f);
            transform.Rotate(0, look.x, 0);
            pitch = Mathf.Clamp(pitch - look.y, -75f, 75f);

            float speed = run ? runSpeed : walkSpeed;
            var v = (transform.forward * move.y + transform.right * move.x) * speed;
            yVel = cc.isGrounded ? -1f : yVel - 9.81f * Time.deltaTime;
            v.y = yVel;
            cc.Move(v * Time.deltaTime);

            // subtle head bob
            float planar = new Vector2(cc.velocity.x, cc.velocity.z).magnitude;
            bobT += Time.deltaTime * bobFrequency * (planar / walkSpeed) * Mathf.PI * 2f;
            float amt = Mathf.Clamp01(planar / walkSpeed) * bobAmount;
            cam.localPosition = camBase + new Vector3(Mathf.Cos(bobT * 0.5f) * amt * 0.5f, Mathf.Sin(bobT) * amt, 0);
            cam.localRotation = Quaternion.Euler(pitch, 0, 0);
        }
    }
}
