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

    /// <summary>
    /// A sink that also needs to know when the transport starts, stops or jumps.
    /// Audio is the reason this exists: it must not be re-seeked every frame, but
    /// it does have to start, pause and re-cue with the clock.
    /// </summary>
    public interface IPvTransportSink
    {
        void OnTransportChanged(bool playing, float time);
    }
}
