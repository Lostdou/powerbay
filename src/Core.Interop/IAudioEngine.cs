namespace PowerBay.Interop;

/// <summary>Lo que la cola necesita del motor de audio; lo implementa <see cref="Player"/> y un falso en los tests.</summary>
public interface IAudioEngine
{
    int Open(string path, TimeSpan? start = null, TimeSpan? end = null, ReplayGainTags? rg = null);
    int SetNext(string path, TimeSpan? start = null, TimeSpan? end = null, ReplayGainTags? rg = null);
    void ClearNext();
    void Play();
    void Pause();
    void Seek(TimeSpan to);
    float Volume { set; }
    PlaybackPosition? Now { get; }
    PlayerState State { get; }
}
