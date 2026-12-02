using System.ComponentModel;
using System.Runtime.CompilerServices;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.ViewModels.Capture;

public sealed class CaptureSettingsViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly CaptureService service;
    private string? error;
    public CaptureSettingsViewModel(CaptureService service)
    { this.service = service; service.PreferencesChanged += PreferencesChanged; }
    public string HotkeyText => service.HotkeyText;
    public string WatermarkText
    {
        get => service.Preferences.WatermarkText;
        set { try { service.SetWatermarkText(value); Error = null; } catch (ArgumentException e) { Error = e.Message; } }
    }
    public string OcrLanguage { get => service.Preferences.OcrLanguage; set => Update(value, SaveFolder, ImageFormat); }
    public string SaveFolder { get => service.Preferences.Folder; set => Update(OcrLanguage, value, ImageFormat); }
    public string ImageFormat { get => service.Preferences.ImageFormat; set => Update(OcrLanguage, SaveFolder, value); }
    public string? Error { get => error; private set { error = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool RecordHotkey(string text)
    {
        bool result = service.TrySetHotkey(text, out var message);
        Error = message; Changed(nameof(HotkeyText)); return result;
    }
    public void ChooseFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Chọn thư mục lưu ảnh chụp", InitialDirectory = SaveFolder };
        if (dialog.ShowDialog() == true) SaveFolder = dialog.FolderName;
    }
    private void Update(string language, string folder, string format)
    {
        try { service.SetOptions(language, folder, format); Error = null; }
        catch (ArgumentException e) { Error = e.Message; }
    }
    private void PreferencesChanged(object? sender, EventArgs e)
    { Changed(nameof(HotkeyText)); Changed(nameof(OcrLanguage)); Changed(nameof(SaveFolder)); Changed(nameof(ImageFormat)); Changed(nameof(WatermarkText)); }
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    public void Dispose() => service.PreferencesChanged -= PreferencesChanged;
}
