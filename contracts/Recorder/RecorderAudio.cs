namespace NeveMedia.Recorder.Protocol;

// Peaks are normalized amplitudes, not RMS. Null means unavailable, never inferred silence.
public sealed record RecorderAudioMeter(double? SystemPeak = null, double? MicrophonePeak = null);
public sealed record RecorderAudioGap(string SourceId, long StartUs, long DurationUs, string Reason);
