using UnityEngine;
using UnityEngine.Scripting;

namespace Sekai.Core
{
    // Serialized sub-feed inputs (15143). MonitorFeedRig consumes these passively;
    // no component on an effect or a sampled rig should start a second camera.
    [Preserve]
    public sealed class SubCamera : MonoBehaviour
    {
        [SerializeField] internal bool activeTarget;
        [SerializeField] internal Transform target;
        [SerializeField] internal bool useCameraParam;
        [SerializeField] internal Transform cameraParameter;
        [SerializeField, HideInInspector] internal Camera currentCamera;
        [SerializeField] internal bool isRenderManyCharacter;
    }
}
