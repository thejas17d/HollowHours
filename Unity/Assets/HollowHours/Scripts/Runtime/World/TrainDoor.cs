using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.World
{
    /// <summary>Sliding gangway / cab door. Opens when a person is within openDistance of its centre (both doors of a
    /// gangway open together: each checks the shared gangway point), closes closeDelay seconds after the last person
    /// left. lockedOpen (detaching gangways) keeps it open; locked keeps it shut. Driven by TrainWorld.Update.</summary>
    public class TrainDoor : MonoBehaviour
    {
        public enum Kind { Gangway, Cab }
        public Kind kind = Kind.Gangway;
        public int car = 1;
        public bool frontEnd;
        public Vector3 slideLocal = new Vector3(0.8f, 0, 0);
        public float openDistance = 1.5f;
        public float closeDelay = 3f;
        public float speed = 1.4f;              // m/s
        public bool locked;
        public bool lockedOpen;
        [Tooltip("Proximity is measured from this point (the gangway centre between two cars). Defaults to the door.")]
        public Transform sensePoint;
        public AudioSource sound;
        public AudioClip openClip, closeClip;

        Vector3 _closed;
        float _open01, _lastNear = -99f;
        bool _wantOpen;

        void Awake() { _closed = transform.localPosition; }

        public float Open01 => _open01;

        public void Tick(float dt, List<Transform> people)
        {
            if (locked) { _wantOpen = false; }
            else
            {
                Vector3 c = sensePoint != null ? sensePoint.position : transform.position;
                for (int i = 0; i < people.Count; i++)
                {
                    var p = people[i].position;
                    float dx = p.x - c.x, dz = p.z - c.z, dy = p.y - c.y;
                    if (dx * dx + dz * dz < openDistance * openDistance && dy > -1.0f && dy < 2.5f) { _lastNear = Time.time; break; }
                }
                bool want = lockedOpen || Time.time - _lastNear < closeDelay;
                if (want != _wantOpen && sound != null)
                {
                    var clip = want ? openClip : closeClip;
                    if (clip != null) { sound.pitch = Random.Range(0.94f, 1.06f); sound.PlayOneShot(clip); }
                }
                _wantOpen = want;
            }
            float target = _wantOpen ? 1f : 0f;
            if (Mathf.Approximately(_open01, target)) return;
            float len = Mathf.Max(0.1f, slideLocal.magnitude);
            _open01 = Mathf.MoveTowards(_open01, target, dt * speed / len);
            float e = _open01 * _open01 * (3f - 2f * _open01);
            transform.localPosition = _closed + slideLocal * e;
        }
    }
}
