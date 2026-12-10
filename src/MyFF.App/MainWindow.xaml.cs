using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MyFF.Core;
using Windows.Graphics;

namespace MyFF.App;

public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private readonly Dictionary<PerfMode, (Button Btn, TextBlock Title)> _modeTiles = new();
    private PerfMode? _currentMode;
    private int _backlightIndex = -1;
    private bool _suppressEvents;
    private bool _setupPasswordRequired;
    private string? _biosPassword;

    public MainWindow()
    {
        InitializeComponent();

        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "myff.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        VersionText.Text = "myFF 0.2.0";
        foreach (var (label, _) in BrokerReply.BacklightTimeouts)
            BacklightTimeoutBox.Items.Add(new ComboBoxItem { Content = label });

        _ = LoadAllAsync();
    }

    public void ApplyInitialBounds()
    {
        var scale = Content?.XamlRoot?.RasterizationScale ?? 0;
        if (scale <= 0)
        {
            var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            scale = dpi == 0 ? 1.0 : dpi / 96.0;
        }

        var w = (int)Math.Round(780 * scale);
        var h = (int)Math.Round(450 * scale);
        AppWindow.Resize(new SizeInt32(w, h));

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new PointInt32(
            area.X + Math.Max(0, (area.Width - w) / 2),
            area.Y + Math.Max(0, (area.Height - h) / 2)));
    }

    private async Task LoadAllAsync()
    {
        var devTask = Task.Run(DeviceInfoReader.Read);
        var batTask = Task.Run(BatteryInfo.Read);
        var tpTask = Task.Run(TouchpadGestureClient.GetEnabled);
        var brokerTask = Task.Run(BrokerClient.GetSnapshot);

        await Task.WhenAll(devTask, batTask, tpTask, brokerTask);

        ApplyIdentity(devTask.Result);
        ApplyBattery(batTask.Result);
        ApplyTouchpad(tpTask.Result);
        ApplyBroker(brokerTask.Result);
    }

    private void ApplyIdentity(DeviceInfo info)
    {
        var model = string.IsNullOrWhiteSpace(info.Model) ? "未知机型" : info.Model;
        if (model.StartsWith("HP ", StringComparison.OrdinalIgnoreCase))
        {
            DeviceBrand.Text = "HP";
            DeviceName.Text = model[3..].Trim();
        }
        else
        {
            DeviceBrand.Text = "设备";
            DeviceName.Text = model;
        }

        SpecCpu.Text = ShortCpu(info.Cpu);
        SpecRam.Text = info.TotalMemoryMb > 0 ? $"{(int)Math.Ceiling(info.TotalMemoryMb / 1024.0)} GB" : "—";
        SpecBios.Text = string.IsNullOrWhiteSpace(info.BiosVersion) ? "—" : info.BiosVersion.Replace("Ver.", "").Trim();
        SpecSerial.Text = string.IsNullOrWhiteSpace(info.SerialNumber) ? "—" : info.SerialNumber;
    }

    private static string ShortCpu(string cpu) =>
        string.IsNullOrWhiteSpace(cpu)
            ? "—"
            : cpu.Replace("Intel(R) Core(TM) ", "", StringComparison.OrdinalIgnoreCase)
                 .Replace("Intel(R) ", "", StringComparison.OrdinalIgnoreCase)
                 .Trim();

    private void ApplyBattery(BatterySnapshot bat)
    {
        BatteryPercent.Text = bat.Percent is { } p ? $"{p}%" : "—";
        BatteryState.Text = bat.OnAc ? "已接通电源" : "使用电池";
        BatteryHealthBar.Value = bat.HealthPercent ?? 0;

        BatteryCapacity.Text = bat.FullChargeMWh is { } full
            ? bat.DesignMWh is { } design
                ? $"{full / 1000.0:0.0} / {design / 1000.0:0.0} Wh · {bat.HealthPercent:0}% 健康"
                : $"{full / 1000.0:0.0} Wh"
            : "电池容量不可用";

        BatteryCycles.Text = bat.CycleCount is { } c ? $"循环 {c} 次" : "";
    }

    private void ApplyTouchpad(bool? enabled)
    {
        _suppressEvents = true;
        TouchpadGestureSwitch.IsEnabled = enabled.HasValue;
        TouchpadGestureSwitch.IsOn = enabled == true;
        UpdateTouchpadVisual(enabled == true);
        if (!enabled.HasValue)
            ToolTipService.SetToolTip(TouchpadGestureSwitch, "未检测到支持边缘手势的触控板");
        _suppressEvents = false;
    }

    private void UpdateTouchpadVisual(bool on)
    {
        var brush = (Brush)Application.Current.Resources[
            on ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDefaultBrush"];
        TpEdgeLeft.Background = brush;
        TpEdgeRight.Background = brush;
    }

    private void ApplyBroker(BrokerReply snap)
    {
        _suppressEvents = true;
        BrokerBar.IsOpen = !snap.Ok;
        BuildModeGrid(snap);

        _setupPasswordRequired = snap.SetupPasswordSet;

        FanAlwaysOnSwitch.IsOn = snap.FanAlwaysOn == true;
        FanAlwaysOnSwitch.IsEnabled = snap.Ok && snap.FanWritable;
        if (!FanAlwaysOnSwitch.IsEnabled)
            ToolTipService.SetToolTip(FanAlwaysOnSwitch, "本机固件不支持修改此设置");

        BacklightTimeoutBox.IsEnabled = snap.Ok && snap.BacklightWritable;
        _backlightIndex = snap.BacklightIndex is { } bi ? bi : -1;
        BacklightTimeoutBox.SelectedIndex = _backlightIndex;
        if (!BacklightTimeoutBox.IsEnabled)
            ToolTipService.SetToolTip(BacklightTimeoutBox, "本机固件不支持修改此设置");

        StartupSwitch.IsEnabled = snap.Ok && snap.StartupEnabled.HasValue;
        StartupSwitch.IsOn = snap.StartupEnabled == true;
        if (!StartupSwitch.IsEnabled)
            ToolTipService.SetToolTip(StartupSwitch, "未注册后台启动任务");

        _suppressEvents = false;
    }

    private void BuildModeGrid(BrokerReply snap)
    {
        ModeGrid.Children.Clear();
        _modeTiles.Clear();

        var supported = PerfModes.All.Where(m => !snap.Ok || PerfModes.IsSupported(snap.SupportedMask, m)).ToList();
        var unsupported = snap.Ok ? PerfModes.All.Where(m => !PerfModes.IsSupported(snap.SupportedMask, m)).ToList() : [];

        UnsupportedModesText.Text = unsupported.Count > 0
            ? "本机不支持：" + string.Join("、", unsupported.Select(PerfModes.DisplayName))
            : string.Empty;

        var tileStyle = (Style)Application.Current.Resources["ModeTileButton"];
        var descStyle = (Style)Application.Current.Resources["Muted"];

        for (int i = 0; i < supported.Count; i++)
        {
            var mode = supported[i];
            var title = new TextBlock { Text = PerfModes.DisplayName(mode), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            var sub = new TextBlock { Text = ModeHint(mode), Style = descStyle };
            var panel = new StackPanel { Spacing = 3, Children = { title, sub } };

            var btn = new Button
            {
                Style = tileStyle,
                Content = panel,
                Tag = mode,
                IsEnabled = snap.Ok,
            };
            AutomationProperties.SetAutomationId(btn, $"ModeBtn_{mode}");
            AutomationProperties.SetName(btn, PerfModes.DisplayName(mode));
            btn.Click += OnModeTileClicked;

            Grid.SetRow(btn, i / 3);
            Grid.SetColumn(btn, i % 3);
            ModeGrid.Children.Add(btn);
            _modeTiles[mode] = (btn, title);
        }

        _currentMode = snap.Mode;
        UpdateModeSelection();
    }

    private void UpdateModeSelection()
    {
        var accentBorder = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var accentText = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        var defaultBorder = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        var defaultText = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        var defaultBg = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        var activeBg = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];

        foreach (var (mode, (btn, title)) in _modeTiles)
        {
            var selected = _currentMode == mode;
            btn.BorderBrush = selected ? accentBorder : defaultBorder;
            btn.BorderThickness = new Thickness(selected ? 1.5 : 1);
            btn.Background = selected ? activeBg : defaultBg;
            title.Foreground = selected ? accentText : defaultText;
        }
    }

    private static string ModeHint(PerfMode mode) => mode switch
    {
        PerfMode.Performance => "满载释放",
        PerfMode.Balanced => "日常推荐",
        PerfMode.Cool => "优先降温",
        PerfMode.Quiet => "平衡低噪",
        PerfMode.PowerSaver => "延长续航",
        PerfMode.Auto => "自动调度",
        PerfMode.Silent => "低噪运行",
        _ => "",
    };

    private void OnNavChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var isSys = Equals(sender.SelectedItem?.Tag, "sys");
        ControlPane.Visibility = isSys ? Visibility.Collapsed : Visibility.Visible;
        SystemPane.Visibility = isSys ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnModeTileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PerfMode mode } || mode == _currentMode) return;

        var prev = _currentMode;
        _currentMode = mode;
        UpdateModeSelection();

        var res = await Task.Run(() => BrokerClient.SetMode(mode));
        if (res.Ok)
        {
            ErrorBar.IsOpen = false;
            return;
        }

        _currentMode = prev;
        UpdateModeSelection();
        ShowError("切换失败", $"切换到「{PerfModes.DisplayName(mode)}」失败，返回码 {res.ReturnCode}。");
    }

    private async void OnTouchpadGestureToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var target = TouchpadGestureSwitch.IsOn;
        UpdateTouchpadVisual(target);

        var err = await Task.Run(() => TouchpadGestureClient.SetEnabled(target));
        if (err == 0) { ErrorBar.IsOpen = false; return; }

        _suppressEvents = true;
        TouchpadGestureSwitch.IsOn = !target;
        UpdateTouchpadVisual(!target);
        _suppressEvents = false;
        ShowError("触控板设置失败", $"更新边缘手势失败 (Win32={err})。");
    }

    private async void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var target = StartupSwitch.IsOn;
        var res = await Task.Run(() => BrokerClient.SetStartup(target));
        if (res.Ok) { ErrorBar.IsOpen = false; return; }

        _suppressEvents = true;
        StartupSwitch.IsOn = !target;
        _suppressEvents = false;
        ShowError("开机启动设置失败", $"更新计划任务失败，返回码 {res.ReturnCode}。");
    }

    private async void OnFanAlwaysOnToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var target = FanAlwaysOnSwitch.IsOn;
        var pw = await EnsureBiosPasswordAsync();
        if (pw is null)
        {
            _suppressEvents = true;
            FanAlwaysOnSwitch.IsOn = !target;
            _suppressEvents = false;
            return;
        }

        var res = await Task.Run(() => BrokerClient.SetFanAlwaysOn(target, pw));
        if (res.Ok)
        {
            ErrorBar.IsOpen = false;
            RebootBar.IsOpen = true;
            return;
        }

        HandleBiosWriteError("风扇常转", res.ReturnCode);
        _suppressEvents = true;
        FanAlwaysOnSwitch.IsOn = !target;
        _suppressEvents = false;
    }

    private async void OnBacklightTimeoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || BacklightTimeoutBox.SelectedIndex < 0 || BacklightTimeoutBox.SelectedIndex == _backlightIndex) return;
        var idx = (byte)BacklightTimeoutBox.SelectedIndex;
        var pw = await EnsureBiosPasswordAsync();
        if (pw is null)
        {
            _suppressEvents = true;
            BacklightTimeoutBox.SelectedIndex = _backlightIndex;
            _suppressEvents = false;
            return;
        }

        var res = await Task.Run(() => BrokerClient.SetBacklightTimeout(idx, pw));
        if (res.Ok)
        {
            _backlightIndex = idx;
            ErrorBar.IsOpen = false;
            RebootBar.IsOpen = true;
            return;
        }

        HandleBiosWriteError("键盘背光超时", res.ReturnCode);
        _suppressEvents = true;
        BacklightTimeoutBox.SelectedIndex = _backlightIndex;
        _suppressEvents = false;
    }

    private async void OnRebootClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "确认重启电脑？",
            Content = "重启后新的 BIOS 设置将由固件加载生效。请先保存未保存的工作。",
            PrimaryButtonText = "立即重启",
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            Process.Start(new ProcessStartInfo { FileName = "shutdown.exe", Arguments = "/r /t 0", CreateNoWindow = true, UseShellExecute = false });
    }

    /// <summary>
    /// Never attempts a blind empty-password call when Setup Password is set (3 failures lock WMI until reboot).
    /// Returns null if the user cancelled the prompt; returns "" when no password is required.
    /// </summary>
    private async Task<string?> EnsureBiosPasswordAsync()
    {
        if (!_setupPasswordRequired) return string.Empty;
        if (!string.IsNullOrEmpty(_biosPassword)) return _biosPassword;

        var box = new PasswordBox { PlaceholderText = "BIOS Setup 密码", PasswordRevealMode = PasswordRevealMode.Peek };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "需要 BIOS Setup 密码",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "修改此项需要 BIOS 管理员密码。密码仅保留在本次运行内存中，不写入磁盘。", TextWrapping = TextWrapping.Wrap },
                    box,
                },
            },
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary || box.Password.Length == 0)
            return null;

        _biosPassword = box.Password;
        return _biosPassword;
    }

    private void HandleBiosWriteError(string setting, uint rc)
    {
        if (rc == 6)
        {
            _biosPassword = null;
            ShowError("固件拒绝写入", $"「{setting}」写入失败（返回码 6）：密码错误或已触发 3 次失败锁定，请核对密码或在重启后再试。");
        }
        else
        {
            ShowError("固件拒绝写入", $"「{setting}」写入失败，返回码 {rc}。");
        }
    }

    private void OnDocsClicked(object sender, RoutedEventArgs e)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var doc = Path.Combine(dir.FullName, "docs", "bios-protocol.md");
            if (File.Exists(doc))
            {
                Process.Start(new ProcessStartInfo { FileName = doc, UseShellExecute = true });
                return;
            }
        }
    }

    private void ShowError(string title, string message)
    {
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }
}
