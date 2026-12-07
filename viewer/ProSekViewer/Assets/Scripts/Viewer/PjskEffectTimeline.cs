using System;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

// The game's effect timeline is a real Unity Timeline asset, but its tracks and
// clips are custom types from Assembly-CSharp that a viewer build does not have.
// Unity binds a serialized MonoBehaviour to a script by assembly, *namespace* and
// class name, so shipping types with the same names makes the serialized track and
// clip data load into them instead of being dropped as missing scripts. Field names
// and types mirror the game's (dump.cs) so the serialized values land in the right
// slots.
//
// The types have to sit in the global namespace: the game's MonoScripts record an
// empty namespace, and a namespaced class with the same name does not match.
//
// None of the game's behaviour is reproduced here: these types only carry the data.
// PjskEffectPlayback (LivePvPlayer) reads the clip timing from the TimelineAsset and
// spawns the referenced prefabs itself.

/// <summary>Per-clip data of the game's <c>LiveEffectClip</c>.</summary>
[Serializable]
public class LiveEffectBehaviour
{
    public string parentNodeName;
    public GameObject prefab;
    public AnimationClip clip;
    public Transform trackBinding;
}

/// <summary>The game's effect clip: which prefab, under which stage node.</summary>
public class LiveEffectClip : PlayableAsset
{
    public LiveEffectBehaviour template;

    public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
    {
        // Timeline is only used to read the timing; spawning is done by
        // LivePvPlayer, so the clip itself contributes no playable.
        return Playable.Null;
    }
}

/// <summary>The game's effect track; carries the clip list and its timing.</summary>
[TrackBindingType(typeof(GameObject))]
[TrackClipType(typeof(LiveEffectClip))]
public class LiveEffectTrack : TrackAsset
{
}
