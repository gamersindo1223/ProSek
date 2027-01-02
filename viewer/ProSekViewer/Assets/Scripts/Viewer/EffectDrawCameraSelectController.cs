using UnityEngine;
using UnityEngine.Scripting;

namespace Sekai.Core.Live
{
    // Serialized effect marker (15476). The viewer evaluates it after animation sampling,
    // not in Update, so paused seeks and synchronous captures see the same selection.
    [Preserve]
    public sealed class EffectDrawCameraSelectController : MonoBehaviour
    {
        [SerializeField] private DisplayCameraLayerKinds _displayCameraLayerKind;

        internal DisplayCameraLayerKinds Layer
        {
            get => _displayCameraLayerKind;
            set => _displayCameraLayerKind = value;
        }
    }
}
