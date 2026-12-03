using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;

namespace NeveMedia.Desktop.Verification;

/// <summary>Compiled Settings window and glossary bindings, using only in-memory services.</summary>
internal static class GlossaryUiVerification
{
    public static async Task RenderAsync(string output, MainViewModel shell, Action<bool, string> report)
    {
        var results = new List<string>();
        void check(bool condition, string name) { report(condition, name); results.Add("PASS " + name); }
        string bindings = Path.Combine(output, "glossary-bindings.log");
        using var listener = new TextWriterTraceListener(bindings);
        var trace = PresentationTraceSources.DataBindingSource;
        var previousLevel = trace.Switch.Level;
        trace.Listeners.Add(listener); trace.Switch.Level = SourceLevels.Warning;
        try
        {
            foreach (int width in new[] { 820, 1000 })
            {
                var store = new Store();
                var glossary = new GlossaryViewModel(store);
                await glossary.InitializeAsync();
                using var translation = new TranslationSettingsViewModel(new Keys(), new Usage(),
                    [new Translator(TranslationEngines.GoogleNmt), new Translator(TranslationEngines.Gemini)],
                    () => Task.FromResult(TranslationEngineChoice.Default), _ => Task.CompletedTask) { Glossary = glossary };
                await translation.InitializeAsync();
                var settings = new SettingsViewModel(shell); settings.ConfigureTranslation(translation); settings.SelectTab("translation");
                var window = new SettingsWindow { DataContext = settings, Width = width, Height = 780,
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                try
                {
                    window.Show(); await Idle(window);
                    var view = Walk(window).OfType<TranslationSettingsView>().Single();
                    var block = (Border)view.FindName("GlossaryBlock");
                    var table = (DataGrid)view.FindName("GlossaryTable");
                    var scroll = Ancestor<ScrollViewer>(block);
                    check(settings.SelectedTabIndex == 4 && settings.SubtitleTabIndex == 2, $"glossary settings translation tab {width}");
                    check(table.Items.Count == 12 && table.Columns.Count == 6 && table.SelectionMode == DataGridSelectionMode.Extended,
                        $"glossary table populated six columns multi-select {width}");
                    var toggle = Walk(block).OfType<CheckBox>().Single(c => Equals(c.Content, "Dùng thuật ngữ khi dịch"));
                    check(toggle.IsChecked == true && toggle.IsEnabled, $"glossary enabled by default {width}");
                    var buttons = Walk(block).OfType<Button>().Where(b => b.Content is string).ToArray();
                    foreach (string caption in new[] { "Thêm mới", "Lưu mục", "Xóa đã chọn", "Nhập CSV…", "Xuất CSV…" })
                    {
                        var button = buttons.Single(b => Equals(b.Content, caption));
                        var bounds = button.TransformToAncestor(block).TransformBounds(new Rect(button.RenderSize));
                        check(button.IsEnabled && button.ActualWidth > 0 && bounds.Left >= 0 && bounds.Right <= block.ActualWidth + 1,
                            $"glossary action fits {caption} {width}");
                    }
                    check(block.ActualWidth <= scroll.ViewportWidth + 1 && table.ActualWidth <= block.ActualWidth &&
                        table.Columns.Sum(c => c.ActualWidth) <= table.ActualWidth + 1, $"glossary table and editor fit without horizontal clipping {width}");
                    table.SelectedItem = glossary.Entries[0]; await Idle(window);
                    check(glossary.Source == "NeveMedia" && Walk(block).OfType<TextBox>().Any(t => t.Text == "NeveMedia"),
                        $"glossary selection fills edit form {width}");
                    glossary.Target = "Nê-vê Media";
                    Click(buttons, "Lưu mục"); await Idle(window);
                    check(store.Document.Entries[0].Target == "Nê-vê Media" && glossary.Entries.Count == 12, $"glossary edit button saves row {width}");
                    Click(buttons, "Thêm mới"); glossary.Source = "New term"; glossary.Target = "Thuật ngữ mới";
                    Click(buttons, "Lưu mục"); await Idle(window);
                    check(glossary.Entries.Count == 13, $"glossary add button saves new row {width}");
                    table.SelectedItem = glossary.Entries[^1]; Click(buttons, "Xóa đã chọn"); await Idle(window);
                    check(glossary.Entries.Count == 12, $"glossary single delete button removes selection {width}");
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + block.TransformToAncestor(scroll).Transform(new Point()).Y);
                    await Idle(window);
                    check(InViewport(table, scroll) && InViewport(toggle, scroll), $"glossary table and toggle visible after scroll {width}");
                    Save((FrameworkElement)window.Content, Path.Combine(output, $"glossary-settings-{width}-table.png"));
                    buttons[^1].BringIntoView(); await Idle(window);
                    check(buttons.All(b => InViewport(b, scroll)), $"glossary all action buttons visible after scroll {width}");
                    Save((FrameworkElement)window.Content, Path.Combine(output, $"glossary-settings-{width}-editor.png"));
                    toggle.IsChecked = false; await glossary.FlushAsync(); await Idle(window);
                    check(!store.Document.Enabled, $"glossary toggle persists without cloud calls {width}");
                    await glossary.DeleteAsync(glossary.Entries.ToArray());
                    await glossary.ImportAsync(GlossaryCsv.Header + "\n神经网络,\"mạng nơ ron\",zh,vi,false,true\ninvalid");
                    await Idle(window);
                    check(table.Items.Count == 1 && glossary.Status.Contains("bỏ qua 1", StringComparison.Ordinal), $"glossary CSV import status binding {width}");
                    check(GlossaryCsv.Import(glossary.ExportCsv()).Entries.Count == 1, $"glossary CSV export round trip {width}");
                    Save((FrameworkElement)window.Content, Path.Combine(output, $"glossary-settings-{width}-import.png"));
                }
                finally { window.Close(); }
            }
            listener.Flush(); check(new FileInfo(bindings).Length == 0, "glossary zero WPF binding warnings");
            File.WriteAllLines(Path.Combine(output, "glossary-checks.log"), results);
        }
        finally { trace.Listeners.Remove(listener); trace.Switch.Level = previousLevel; }
    }
    private static void Click(IEnumerable<Button> buttons, string caption) =>
        buttons.Single(b => Equals(b.Content, caption)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Idle(Window window) { window.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
    private static bool InViewport(FrameworkElement element, ScrollViewer scroll)
    {
        var rect = element.TransformToAncestor(scroll).TransformBounds(new Rect(element.RenderSize));
        return element.IsVisible && rect.Left >= -1 && rect.Right <= scroll.ViewportWidth + 1 && rect.Top >= -1 && rect.Bottom <= scroll.ViewportHeight + 1;
    }
    private static T Ancestor<T>(DependencyObject element) where T : DependencyObject
    {
        while (VisualTreeHelper.GetParent(element) is { } parent) { if (parent is T typed) return typed; element = parent; }
        throw new InvalidOperationException("Glossary is not inside the Settings scroll viewport.");
    }
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var descendant in Walk(child)) yield return descendant; }
    }
    private static void Save(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
    private sealed class Store : IGlossaryStore
    {
        public GlossaryDocument Document = new(true, new GlossaryEntry[] { new("NeveMedia", "NeveMedia"),
            new("神经网络", "mạng nơ ron", "zh", "vi"), new("machine learning", "học máy", "en", "vi") }
            .Concat(Enumerable.Range(0, 9).Select(i => new GlossaryEntry("Technical term " + i, "Thuật ngữ chuyên ngành " + i))).ToArray());
        public Task<GlossaryDocument> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Document);
        public Task SaveAsync(GlossaryDocument document, CancellationToken cancellationToken = default)
        { Document = Glossary.Validate(document); return Task.CompletedTask; }
    }
    private sealed class Keys : ITranslationKeyStore
    {
        public Task<bool> HasKeyAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string?> GetKeyAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetKeyAsync(string id, string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ClearKeyAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Usage : ITranslationUsageMeter
    {
        public Task<TranslationUsage> GetAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(new TranslationUsage(id, 0, 500_000));
        public Task AddAsync(string id, int characters, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Translator(string id) : ITextTranslator
    {
        public string EngineId => id;
        public string DisplayName => "GIẢ LẬP · " + id;
        public bool SendsTextOffDevice => false;
        public Task<string> TranslateAsync(string text, string source, string target, IReadOnlyList<string> context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Render verification must never translate or call a network service.");
    }
}
