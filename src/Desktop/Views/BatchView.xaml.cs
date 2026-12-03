using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class BatchView : UserControl
{
    private BatchViewModel? attached;
    public BatchView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach(); Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => { Detach(); if (IsLoaded) Attach(); };
    }
    private void Attach()
    {
        if (attached is not null || DataContext is not BatchViewModel model) return;
        attached = model; model.FilePickerRequested += PickFiles; model.OpenOutputRequested += OpenOutput;
    }
    private void Detach()
    {
        if (attached is null) return;
        attached.FilePickerRequested -= PickFiles; attached.OpenOutputRequested -= OpenOutput; attached = null;
    }
    private void PickFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Thêm file vào hàng đợi", Filter = "File media|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.mp3;*.wav;*.m4a;*.flac|Tất cả file|*.*" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) attached?.AddFiles(dialog.FileNames);
    }
    private void DragFiles(object sender, DragEventArgs e)
    { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    private void DropFiles(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) attached?.AddFiles(files);
        e.Handled = true;
    }
    private static void OpenOutput(string path)
    {
        try
        {
            if (Path.GetDirectoryName(path) is not { } directory || !Directory.Exists(directory)) throw new IOException("Thư mục kết quả không còn tồn tại.");
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false }; start.ArgumentList.Add(directory); Process.Start(start);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        { MessageBox.Show(error.Message, "Không mở được thư mục kết quả"); }
    }
}
