using System.Globalization;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class CloudTranslationEngineViewModel : ObservableObject, IDisposable
{
    private readonly ITranslationKeyStore keys;
    private readonly ITranslationUsageMeter meter;
    private readonly ITextTranslator translator;
    private readonly TimeSpan timeout;
    private CancellationTokenSource? cancellation;
    private bool busy, hasKey, keyChecked, nearQuota;
    private string status = "", usageText = "Đang đọc hạn mức tháng…";
    public CloudTranslationEngineViewModel(ITranslationKeyStore keys, ITranslationUsageMeter meter,
        ITextTranslator translator, TimeSpan? connectionTimeout = null)
    {
        this.keys = keys; this.meter = meter; this.translator = translator;
        timeout = connectionTimeout ?? TimeSpan.FromSeconds(15);
        TestCommand = new(TestConnectionAsync, _ => SetStatus("Không thử được kết nối. Hãy thử lại."), () => !IsBusy);
        DeleteCommand = new(DeleteKeyAsync, _ => SetStatus("Không xóa được key. Hãy thử lại."), () => !IsBusy && HasKey);
        CancelCommand = new(_ => cancellation?.Cancel(), _ => IsBusy && cancellation is not null);
    }
    public string EngineId => translator.EngineId;
    public string DisplayName => translator.DisplayName;
    public bool IsBusy => busy;
    public bool CanEdit => !busy;
    public bool HasKey => hasKey;
    public bool KeyChecked => keyChecked;
    public string KeyStatus => !keyChecked ? "Đang kiểm tra key…" : hasKey ? "Đã lưu" : "Chưa có key";
    public string Status => status;
    public string UsageText => EngineId == TranslationEngines.GoogleNmt ? usageText : "Tính phí theo token nếu vượt gói miễn phí của Google";
    public bool NearQuota => nearQuota;
    public AsyncCommand TestCommand { get; }
    public AsyncCommand DeleteCommand { get; }
    public RelayCommand CancelCommand { get; }
    public async Task RefreshAsync()
    {
        if (busy) return;
        SetBusy(true);
        try { await ReadStateAsync(); }
        catch { SetStatus("Không đọc được trạng thái key hoặc hạn mức tháng. Hãy thử lại."); }
        finally { SetBusy(false); }
    }
    private async Task ReadStateAsync()
    {
        hasKey = await Task.Run(() => keys.HasKeyAsync(EngineId)); keyChecked = true;
        Changed(nameof(HasKey)); Changed(nameof(KeyChecked)); Changed(nameof(KeyStatus));
        await ReadUsageAsync();
    }
    private async Task ReadUsageAsync()
    {
        if (EngineId != TranslationEngines.GoogleNmt) return;
        var usage = await Task.Run(() => meter.GetAsync(EngineId));
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        usageText = $"Đã dùng {usage.CharactersThisMonth.ToString("N0", culture)} / {usage.FreeCharactersPerMonth.ToString("N0", culture)} ký tự tháng này";
        nearQuota = usage.FreeCharactersPerMonth > 0 && usage.CharactersThisMonth >= usage.FreeCharactersPerMonth * 0.8m;
        Changed(nameof(UsageText)); Changed(nameof(NearQuota));
    }
    // PasswordBox supplies this argument only for the duration of the write. No key field or bindable property exists.
    public async Task SaveKeyAsync(string apiKey)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            await Task.Run(() => keys.SetKeyAsync(EngineId, apiKey));
            apiKey = "";
            hasKey = keyChecked = true;
            Changed(nameof(HasKey)); Changed(nameof(KeyChecked)); Changed(nameof(KeyStatus));
            SetStatus("Đã lưu key an toàn cho tài khoản Windows hiện tại.");
        }
        catch (ArgumentException) { SetStatus("API key phải có 20–256 ký tự và không chứa khoảng trắng hoặc xuống dòng."); }
        catch { SetStatus("Không lưu được key. Hãy thử lại."); }
        finally { apiKey = ""; SetBusy(false); }
    }
    public async Task DeleteKeyAsync()
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            await Task.Run(() => keys.ClearKeyAsync(EngineId));
            hasKey = false; keyChecked = true;
            Changed(nameof(HasKey)); Changed(nameof(KeyChecked)); Changed(nameof(KeyStatus));
            SetStatus("Đã xóa key.");
        }
        catch { SetStatus("Không xóa được key. Hãy thử lại."); }
        finally { SetBusy(false); }
    }
    public async Task TestConnectionAsync()
    {
        if (busy) return;
        using var operation = new CancellationTokenSource(timeout);
        cancellation = operation; SetBusy(true); SetStatus("Đang thử kết nối…");
        try
        {
            // WaitAsync also bounds a translator that fails to observe cancellation; no network code lives in the UI.
            var translated = await Task.Run(() => translator.TranslateAsync("Hello.", "en", "vi", [], operation.Token), operation.Token).WaitAsync(operation.Token);
            SetStatus("Kết nối thành công: " + translated);
        }
        catch (OperationCanceledException) { SetStatus("Đã hủy hoặc hết thời gian thử kết nối (15 giây)."); }
        catch (TranslationException error) { SetStatus(ErrorMessage(error.Code)); }
        catch { SetStatus("Không thử được kết nối. Hãy kiểm tra mạng và thử lại."); }
        finally
        {
            cancellation = null;
            try { await ReadUsageAsync(); }
            catch { SetStatus(status + " · Không đọc được hạn mức tháng."); }
            SetBusy(false);
        }
    }
    public static string ErrorMessage(string code) => code switch
    {
        "NoKey" => "Chưa lưu API key cho engine này.",
        "InvalidKey" => "API key không hợp lệ hoặc chưa được cấp quyền dịch. Hãy nhập lại key.",
        "QuotaExceeded" => "Đã hết hạn mức dịch. Hãy kiểm tra hạn mức tài khoản Google.",
        "RateLimited" => "Dịch vụ đang giới hạn tốc độ. Hãy thử lại sau.",
        "Network" => "Không kết nối được dịch vụ dịch. Hãy kiểm tra mạng và thử lại.",
        "BadResponse" => "Dịch vụ trả dữ liệu không hợp lệ. Hãy thử lại sau.",
        "UnsupportedLanguage" => "Engine chưa hỗ trợ cặp ngôn ngữ này.",
        _ => "Không thử được kết nối. Hãy kiểm tra cấu hình và thử lại."
    };
    private void SetStatus(string text) { status = text; Changed(nameof(Status)); }
    private void SetBusy(bool value)
    {
        busy = value; Changed(nameof(IsBusy)); Changed(nameof(CanEdit));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public void Dispose() => cancellation?.Cancel();
}
