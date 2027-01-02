using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    // The viewer samples these clips in absolute song time, never through a second director.
    public abstract class CueClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps => ClipCaps.ClipIn | ClipCaps.SpeedMultiplier | ClipCaps.Blending;
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }

    public abstract class ActorCueClip : CueClip { }
    public abstract class StageCueClip : CueClip { }
}
