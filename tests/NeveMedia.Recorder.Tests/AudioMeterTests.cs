using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Recorder.Protocol;
using NeveMedia.Recorder.Worker;

namespace NeveMedia.Recorder.Tests;

public sealed class AudioMeterTests
{
    [Fact]
    public void Coalesces_native_peaks_by_source_id_and_drains_without_buffering_packets()
    {
        var meter = new AudioPeakAccumulator();
        meter.Configure("speaker", "mic"); meter.SetActive(true);
        for (int i = 0; i < 10_000; i++) { meter.Add("mic", 0.25); meter.Add("speaker", 0.5); }
        meter.Add("speaker", 0.1); meter.Add("unselected", 1);
        Assert.Equal(new RecorderAudioMeter(0.5, 0.25), meter.Take());
        Assert.Equal(new RecorderAudioMeter(), meter.Take());
    }

    [Fact]
    public void Silence_is_a_measured_zero_missing_packets_are_unavailable_and_neither_is_a_gap()
    {
        var meter = new AudioPeakAccumulator();
        meter.Configure("speaker", null); meter.SetActive(true);
        meter.Add("speaker", 0);
        Assert.Equal(new RecorderAudioMeter(0, null), meter.Take());
        Assert.Equal(new RecorderAudioMeter(), meter.Take());
    }

    [Fact]
    public void Disabled_audio_pause_stop_and_resume_clear_stale_peaks()
    {
        var meter = new AudioPeakAccumulator();
        meter.Configure(null, null); meter.SetActive(true);
        Assert.Null(meter.Take());
        meter.Configure(null, "mic"); meter.Add("mic", 1);
        meter.SetActive(false); meter.Add("mic", 1);
        Assert.Null(meter.Take());
        meter.SetActive(true);
        Assert.Equal(new RecorderAudioMeter(), meter.Take());
        meter.Add("mic", 0.3);
        Assert.Equal(new RecorderAudioMeter(null, 0.3), meter.Take());
    }

    [Fact]
    public void Invalid_gains_are_ignored_and_overload_is_clamped()
    {
        var meter = new AudioPeakAccumulator();
        meter.Configure("s", "m"); meter.SetActive(true);
        meter.Add("m", double.NaN); meter.Add("m", double.PositiveInfinity); meter.Add("m", -1);
        meter.Add("s", 1.01);
        Assert.Equal(new RecorderAudioMeter(1, null), meter.Take());
    }

    [Theory]
    [InlineData(null, "Loa: —")]
    [InlineData(0d, "Loa: −∞ dBFS")]
    [InlineData(0.5d, "Loa: -6.0 dBFS")]
    [InlineData(1d, "Loa: 0.0 dBFS")]
    public void Dbfs_labels_distinguish_unavailable_from_silence(double? peak, string expected)
        => Assert.Equal(expected, RecordingAudioLevels.Label("Loa", peak));

    [Theory]
    [InlineData(null, null)]
    [InlineData(0d, 1d)]
    [InlineData(0.8d, 0.1d)]
    public async Task Meter_roundtrips_with_schema(double? system, double? mic)
    {
        var payload = new RecorderAudioMeter(system, mic);
        using var stream = new MemoryStream();
        await new NdjsonConnection(stream).WriteAsync(ControlMessage.Create("AudioMeter", payload, ProtocolTests.Id(), 1));
        stream.Position = 0;
        Assert.Equal(payload, (await new NdjsonConnection(stream).ReadAsync())!.ReadPayload<RecorderAudioMeter>());
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public async Task Meter_schema_rejects_invalid_peaks(double peak)
    {
        using var stream = new MemoryStream();
        await Assert.ThrowsAsync<ProtocolException>(async () => await new NdjsonConnection(stream).WriteAsync(
            ControlMessage.Create("AudioMeter", new RecorderAudioMeter(peak), ProtocolTests.Id(), 1)));
    }
}
