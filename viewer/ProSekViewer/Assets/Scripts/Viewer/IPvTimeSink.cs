namespace ProSek.Viewer
{
    /// <summary>
    /// Anything that follows a Live PV's timeline. The camera is the clock: it
    /// owns the playable graph, so every other system (dancers, lights, effects)
    /// is sampled from the same time value and cannot drift out of sync.
    /// </summary>
    public interface IPvTimeSink
    {
        void Sample(float time);
    }

    /// <summary>Receives speed changes without changing the Unity time scale.</summary>
    public interface IPvRateSink
    {
        float PlaybackRate { get; set; }
    }

    /// <summary>Re-cue an audio source on transport events, not every frame.</summary>
    public interface IPvTransportSink
    {
        void OnTransportChanged(bool playing, float time);
    }
}
