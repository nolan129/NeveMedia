param([switch]$Render)
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run with pwsh -STA -File Verification/Inspect-Ui.ps1 [-Render]'
}
$projectRoot = Split-Path $PSScriptRoot -Parent
$binaryRoot = Join-Path $projectRoot 'bin/Debug/net10.0-windows'
$outputRoot = Join-Path $projectRoot 'artifacts/ui-check'
New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
$bindingPath = Join-Path $outputRoot 'binding.log'
[IO.File]::WriteAllText($bindingPath, '')
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
foreach ($assembly in @('Wpf.Ui.Abstractions.dll', 'Wpf.Ui.dll', 'PoC4-UI.dll')) {
    [Reflection.Assembly]::LoadFrom((Join-Path $binaryRoot $assembly)) | Out-Null
}
$listener = [Diagnostics.TextWriterTraceListener]::new($bindingPath)
[System.Diagnostics.PresentationTraceSources]::DataBindingSource.Listeners.Add($listener) | Out-Null
[System.Diagnostics.PresentationTraceSources]::DataBindingSource.Switch.Level = [Diagnostics.SourceLevels]::Warning
$app = [PoC4_UI.App]::new()
$app.InitializeComponent()
$window = [PoC4_UI.MainWindow]::new()
$app.MainWindow = $window
$window.ShowActivated = $false
$window.Opacity = 0
$window.Show()
$vm = $window.DataContext
$root = [Windows.FrameworkElement]$window.Content
function Invoke-UiButton([Windows.UIElement]$button) {
    # Run the native click path, including routed events and command execution.
    $click = $button.GetType().GetMethod('OnClick', [Reflection.BindingFlags]'NonPublic,Instance')
    $click.Invoke($button, $null) | Out-Null
    $button.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
}
$pages = @('home', 'record', 'result', 'player', 'subtitles', 'editor', 'settings', 'recent')
foreach ($size in @(@(1000, 640), @(820, 560), @(1280, 800))) {
    $window.Width = $size[0]
    $window.Height = $size[1]
    foreach ($page in $pages) {
        $vm.Navigate($page)
        $root.Measure([Windows.Size]::new($size[0], $size[1]))
        $root.Arrange([Windows.Rect]::new(0, 0, $size[0], $size[1]))
        $root.UpdateLayout()
        $root.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
        $root.UpdateLayout()
        if ($Render -and $size[0] -eq 1000) {
            $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size[0], $size[1], 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
            $bitmap.Render($root)
            $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
            $stream = [IO.File]::Create((Join-Path $outputRoot ($page + '.png')))
            try { $encoder.Save($stream) } finally { $stream.Dispose() }
        }
        Write-Output "PASS layout $page $($size[0])x$($size[1])"
    }
}
# Exercise the same bound commands as sidebar buttons, plus stateful UI flows.
$sidebar = $window.FindName('Sidebar')
$destinations = @($sidebar.MenuItems | Where-Object { $_ -is [Wpf.Ui.Controls.NavigationViewItem] })
if ($destinations.Count -ne 6) { throw 'Expected exactly six sidebar destinations.' }
foreach ($item in $destinations) {
    if ($null -eq $item.Command) { throw "Unbound sidebar command: $($item.Content)" }
    Invoke-UiButton $item
    if (@($vm.Navigation | Where-Object IsSelected).Count -ne 1) { throw 'Navigation selection must be unique.' }
    if (($vm.Navigation | Where-Object IsSelected).Key -ne $item.CommandParameter) { throw 'Wrong active sidebar item.' }
}
$vm.Navigate('record')
$vm.CurrentPage.SourceIndex = 2
if ($vm.CurrentPage.SourceDescription -ne [PoC4_UI.Mock.SampleData]::RegionSource) { throw 'Source selection binding failed.' }
$vm.CurrentPage.SourceIndex = 0
$vm.Navigate('editor:trim')
if ($vm.CurrentPage.TabIndex -ne 1) { throw 'Trim action must select the trim tab.' }
$vm.Navigate('editor:compress')
if ($vm.CurrentPage.TabIndex -ne 0) { throw 'Compress action must select the compression tab.' }
$vm.Navigate('recent')
foreach ($filter in @(@(1, 2), @(2, 2), @(3, 1), @(0, 5))) {
    $vm.CurrentPage.FilterIndex = $filter[0]
    if ($vm.CurrentPage.Files.Count -ne $filter[1]) { throw 'Sample file filter failed.' }
}
function Descendants([Windows.DependencyObject]$node) {
    for ($i = 0; $i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($node); $i++) {
        $child = [Windows.Media.VisualTreeHelper]::GetChild($node, $i)
        $child
        Descendants $child
    }
}
foreach ($page in @('subtitles', 'editor', 'settings')) {
    $vm.Navigate($page)
    $root.UpdateLayout()
    $tabs = @(Descendants $root | Where-Object { $_ -is [Windows.Controls.TabControl] })
    foreach ($control in $tabs) {
        for ($i = 0; $i -lt $control.Items.Count; $i++) {
            $control.SelectedIndex = $i
            $root.UpdateLayout()
            $root.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
        }
        $control.SelectedIndex = 0
    }
}
$vm.Navigate('record')
$root.UpdateLayout()
$advanced = Descendants $root | Where-Object { $_ -is [Windows.Controls.Expander] } | Select-Object -First 1
$advanced.IsExpanded = $true
$root.UpdateLayout()
$advanced.IsExpanded = $false
$vm.Navigate('result')
$root.UpdateLayout()
$menu = Descendants $root | Where-Object { $_ -is [Wpf.Ui.Controls.DropDownButton] } | Select-Object -First 1
$mouseArgs = [Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, [Environment]::TickCount, [Windows.Input.MouseButton]::Left)
$mouseArgs.RoutedEvent = [Windows.UIElement]::PreviewMouseLeftButtonUpEvent
$menu.RaiseEvent($mouseArgs)
$root.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
foreach ($item in $menu.Flyout.Items) {
    if ($null -eq $item.Command) { throw "Unbound result menu command: $($item.Header)" }
}
$menu.IsDropDownOpen = $false
Write-Output 'PASS six bound sidebar commands, source selection, file filters, editor links, tabs, advanced section and result menu'
$floating = [PoC4_UI.Views.FloatingRecorderWindow]::new()
$floating.DataContext = [PoC4_UI.ViewModels.FloatingRecorderViewModel]::new([Action]{}, [Action]{}, [Action]{})
$floating.DataContext.PauseCommand.Execute($null)
if ($floating.DataContext.PauseIcon -ne 'Play24') { throw 'Pause preview failed.' }
$floating.DataContext.PauseCommand.Execute($null)
if ($floating.DataContext.PauseIcon -ne 'Pause24') { throw 'Resume preview failed.' }
$floating.ShowActivated = $false
$floating.Opacity = 0
$floating.Show()
$floatingRoot = [Windows.FrameworkElement]$floating.Content
$floatingRoot.Measure([Windows.Size]::new(620, 120))
$floatingRoot.Arrange([Windows.Rect]::new(0, 0, 620, 120))
$floatingRoot.UpdateLayout()
$floatingRoot.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
if ($Render) {
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(620, 120, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($floatingRoot)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create((Join-Path $outputRoot 'floating.png'))
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}
if (-not $floating.Topmost) { throw 'The floating window must be Topmost.' }
Write-Output 'PASS floating window creation and Topmost property (transparent; desktop stacking/dragging not tested)'
$listener.Flush()
$listener.Close()
$bindingLog = Get-Content -Raw -LiteralPath (Join-Path $outputRoot 'binding.log') -ErrorAction SilentlyContinue
if ($bindingLog) { throw "Binding diagnostics: $bindingLog" }
$floating.Close()
$window.Close()
$app.Shutdown()




