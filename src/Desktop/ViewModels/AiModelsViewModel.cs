using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class AiModelsViewModel : ObservableObject, IDisposable
{
    private readonly SubtitleGateway gateway;
    private readonly Func<string, bool> confirm;
    public AiModelsViewModel(MainViewModel shell, Func<string, bool>? confirm = null)
    {
        gateway = SubtitleGateway.For(shell);
        gateway.ModelsPage = this;
        this.confirm = confirm ?? (name => System.Windows.MessageBox.Show($"Xóa model {name}? Không thể dùng model này cho đến khi tải lại.", "Xóa model", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.Yes);
        State = Connect();
        gateway.ConnectionChanged += Reconnect;
        RefreshCommand = new(() => State.RefreshAsync(), Fail, () => !State.IsBusy);
        ProbeCommand = new(() => State.ProbeAsync(), Fail);
        InstallCommand = new(() => Selected is { } m ? State.InstallAsync(m.Descriptor.Id) : Task.CompletedTask, Fail, () => gateway.Connected && !State.IsBusy && Selected?.Path is null && Selected?.State is ModelInstallState.NotInstalled or ModelInstallState.Failed);
        RemoveCommand = new(() => Selected is { } m ? State.RemoveAsync(m.Descriptor.Id, this.confirm(m.Descriptor.Name)) : Task.CompletedTask, Fail, () => gateway.Connected && !State.IsBusy && Selected?.Path is not null && Selected?.State is ModelInstallState.Installed or ModelInstallState.Failed);
        VerifyCommand = new(() => Selected is { } m ? State.VerifyAsync(m.Descriptor.Id) : Task.CompletedTask, Fail, () => gateway.Connected && State.CanVerify(Selected));
        InstallCheckedCommand = new(() => State.InstallCheckedAsync(), Fail, () => gateway.Connected && State.CanInstallChecked);
        CheckAllMissingCommand = new RelayCommand(_ => State.CheckAllMissing(), _ => State.CanCheckAny);
        ClearChecksCommand = new RelayCommand(_ => State.ClearChecks(), _ => State.CheckedCount > 0 && !State.IsBusy);
        InstallRuntimeCommand = new(() => State.InstallRuntimeAsync(), Fail, () => State.CanInstallRuntime);
        CancelCommand = new RelayCommand(_ => State.Cancel(), _ => State.IsBusy);
        ChooseDirectoryCommand = new(async () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Chọn thư mục lưu model AI", Multiselect = false, InitialDirectory = System.IO.Directory.Exists(gateway.ModelDirectory) ? gateway.ModelDirectory : null };
            if (dialog.ShowDialog(NeveMedia.Desktop.Services.DialogOwner.Current) != true) return;
            await gateway.ChangeModelDirectoryAsync(dialog.FolderName);
            Changed(nameof(Directory));
            await State.RefreshAsync();                      // existing models in the old folder are NOT moved; the list shows what the new folder contains
        }, Fail, () => gateway.CanChangeModelDirectory && !State.IsBusy);
    }
    private void StateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        var id = Selected?.Descriptor.Id;
        if (id is not null) selected = State.Models.FirstOrDefault(m => m.Descriptor.Id == id);
        Changed(nameof(Selected)); Changed(nameof(SelectedRow)); Changed(nameof(Details)); System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public AiModelsState State { get; private set; }
    private AiModelsState Connect()
    {
        var state = new AiModelsState(gateway.Models, gateway.Runtime) { RuntimeInstaller = gateway.RuntimeInstaller };
        state.PropertyChanged += StateChanged;
        state.RuntimeChanged += () => gateway.Live?.RefreshCommand.Execute(null);
        return state;
    }
    private void Reconnect()
    {
        State.PropertyChanged -= StateChanged;
        State = Connect();
        Selected = null; Changed(nameof(State)); Changed(nameof(Directory));
        RefreshCommand.Execute(null); ProbeCommand.Execute(null);
    }
    private ModelStatus? selected;
    public ModelStatus? Selected { get => selected; set { selected = value; Changed(); Changed(nameof(SelectedRow)); Changed(nameof(Details)); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); } }
    /// <summary>The grid selects <see cref="ModelRow"/> objects; the rest of the page still works with the model status.</summary>
    public ModelRow? SelectedRow
    {
        get => State.Rows.FirstOrDefault(r => r.Descriptor.Id == selected?.Descriptor.Id);
        set { if (value is null && State.Rows.Count == 0) return; Selected = value?.Status; }
    }
    public string Directory => gateway.ModelDirectory;
    public string Details => Selected is { } m ? $"{m.Descriptor.Purpose}\nNgôn ngữ: {m.Descriptor.Languages}\nTải: {m.Descriptor.DownloadBytes / 1_000_000d:0.##} MB · Trên đĩa: {m.Descriptor.InstalledBytes / 1_000_000d:0.##} MB\nLicense: {m.Descriptor.License}\nTrạng thái: {m.State} {m.DownloadFraction:P0}\n{m.Path}\n{m.Error}\n{State.IntegrityText(m.Descriptor.Id)}" : "Chọn model để xem mục đích, ngôn ngữ, dung lượng, license và trạng thái.";
    public AsyncCommand ChooseDirectoryCommand { get; }
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand ProbeCommand { get; }
    public AsyncCommand InstallCommand { get; }
    public AsyncCommand InstallCheckedCommand { get; }
    public RelayCommand CheckAllMissingCommand { get; }
    public RelayCommand ClearChecksCommand { get; }
    public AsyncCommand InstallRuntimeCommand { get; }
    public AsyncCommand RemoveCommand { get; }
    public AsyncCommand VerifyCommand { get; }
    public RelayCommand CancelCommand { get; }
    private void Fail(Exception error) => System.Windows.MessageBox.Show(error.Message, "Model & Tài nguyên");
    public void Dispose()
    {
        State.Cancel();
        State.PropertyChanged -= StateChanged; gateway.ConnectionChanged -= Reconnect;
        if (ReferenceEquals(gateway.ModelsPage, this)) gateway.ModelsPage = null;
    }
}
