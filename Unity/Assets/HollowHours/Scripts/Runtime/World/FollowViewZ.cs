using UnityEngine;

namespace HollowHours.World
{
    /// <summary>Keeps an effect (outside rain) level with the viewer along the train (Z only; X/Y stay fixed beside
    /// the train so no rain falls inside the cars).</summary>
    public class FollowViewZ : MonoBehaviour
    {
        public float offsetZ;
        void LateUpdate()
        {
            var p = transform.position;
            p.z = TrainWorld.ViewPoint.z + offsetZ;
            transform.position = p;
        }
    }
}
