using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Explicit test/render engine; never installed by the default gateway.</summary>
public sealed class FakeModelManager : IModelManager, IAiRuntimeProbe
{
    private readonly List<ModelStatus> models;
    public FakeModelManager(bool installed = true)
    {
        models = new[]
        {
            new ModelDescriptor("whisper-turbo", "Whisper large-v3-turbo · GIẢ LẬP", ModelKind.Asr, "fixture/turbo", "fixture", 1_600_000_000, 1_600_000_000, "MIT", "Đa ngôn ngữ", "Nhận diện cân bằng"),
            new ModelDescriptor("whisper-small", "Whisper small · GIẢ LẬP", ModelKind.Asr, "fixture/small", "fixture", 480_000_000, 480_000_000, "MIT", "Đa ngôn ngữ", "Nhận diện nhẹ / CPU"),
            new ModelDescriptor("nllb-600m", "NLLB-600M CT2 int8 · GIẢ LẬP", ModelKind.Translation, "fixture/nllb", "fixture", 650_000_000, 650_000_000, "CC-BY-NC-4.0", "Anh / Trung → Việt", "Dịch trên CPU"),
            new ModelDescriptor("qwen3-4b", "Qwen3-4B CT2 int8 · GIẢ LẬP", ModelKind.Translation, "fixture/qwen", "fixture", 4_050_000_000, 4_043_029_177, "Apache-2.0", "Anh / Trung → Việt", "Dịch file chất lượng cao · ~4,5 GB VRAM")
        }.Select(d => new ModelStatus(d, installed ? ModelInstallState.Installed : ModelInstallState.NotInstalled, installed ? "fixture://models/" + d.Id : null, null, null)).ToList();
    }
    public Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelStatus>>(models.ToArray());
    public async Task InstallAsync(string modelId, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default)
    {
        int index = models.FindIndex(m => m.Descriptor.Id == modelId);
        if (index < 0) throw new ArgumentException("Model giả không tồn tại.", nameof(modelId));
        try
        {
            for (int step = 1; step <= 4; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                models[index] = models[index] with { State = ModelInstallState.Downloading, DownloadFraction = step / 4d }; progress?.Report(models[index]);
                await Task.Delay(30, cancellationToken);
            }
            models[index] = models[index] with { State = ModelInstallState.Installed, Path = "fixture://models/" + modelId, DownloadFraction = 1 }; progress?.Report(models[index]);
        }
        catch (OperationCanceledException) { models[index] = models[index] with { State = ModelInstallState.NotInstalled, DownloadFraction = null }; throw; }
    }
    public Task RemoveAsync(string modelId, CancellationToken cancellationToken = default)
    {
        int index = models.FindIndex(m => m.Descriptor.Id == modelId);
        if (index < 0) throw new ArgumentException("Model giả không tồn tại.", nameof(modelId));
        models[index] = models[index] with { State = ModelInstallState.NotInstalled, Path = null, DownloadFraction = null }; return Task.CompletedTask;
    }
    public Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AiRuntimeStatus(true, "fixture://python · GIẢ LẬP", true, "GPU giả lập", null));
}
