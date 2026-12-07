using UnityEngine;

// The game's light timeline animates small MonoBehaviour components
// (Sekai/SekaiAmbientLight, Sekai.Core/SekaiCharacterAmbientLight, ...) rather
// than Unity Lights, and the substitute shader is unlit, so the light rig itself
// draws nothing. What it can still do is carry the song's authored ambient
// colour, which is what gives each section of a live its mood.
//
// Unity binds an animation curve to a component by script identity - assembly,
// namespace and class name - so declaring the same classes in the same
// namespaces lets AnimationClip.SampleAnimation drive them, exactly as it does
// in the game. Only the fields the clips animate are mirrored, with the names
// and types from dump.cs; nothing of the game's behaviour is reproduced.

namespace Sekai
{
    /// <summary>Mirror of the game's scene ambient light component.</summary>
    public class SekaiAmbientLight : MonoBehaviour
    {
        public Color ambientColor = Color.white;
        public float intensity = 1f;
        public float glowIntensity = 1f;
    }

    /// <summary>Mirror of the game's directional shadow tint component.</summary>
    public class SekaiDirectionalLight : MonoBehaviour
    {
        public Color shadowColor = Color.white;
        public float shadowThreshold = 1f;
    }
}

namespace Sekai.Core
{
    /// <summary>Mirror of the game's character ambient light component.</summary>
    public class SekaiCharacterAmbientLight : MonoBehaviour
    {
        public Color ambientColor = Color.white;
        public float intensity = 1f;
        public Color specularColor = Color.white;
        public Color outlineColor = Color.white;
        public float outlineBlending = 1f;
        public int formationId;
    }

    /// <summary>Mirror of the game's character rim light component.</summary>
    public class SekaiCharacterRimLight : MonoBehaviour
    {
        public Color rimColor = Color.white;
        public float range = 1f;
        public float emission = 1f;
    }
}
