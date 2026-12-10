using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MyFF.Core;
using Windows.Graphics;

namespace MyFF.App;

public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private PerfMode? _currentMode;
    private bool _suppressEvents;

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

        var w = (int)Math.Round(720 * scale);
        var h = (int)Math.Round(620 * scale);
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
        DeviceName.Text = string.IsNullOrWhiteSpace(info.Model) ? "未知机型" : info.Model;
        DeviceSpec.Text = string.Join(" · ", new[]
        {
            info.Cpu,
            info.TotalMemoryMb > 0 ? $"{(int)Math.Ceiling(info.TotalMemoryMb / 1024.0)} GB" : null,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var bios = string.IsNullOrWhiteSpace(info.BiosVersion) ? "未知" : info.BiosVersion;
        DeviceFirmware.Text = $"BIOS {bios} · 序列号 {info.SerialNumber}";
    }

    private void ApplyBattery(BatterySnapshot bat)
    {
        BatteryState.Text = bat.OnAc ? "已接通电源" : "使用电池";
        BatteryPercent.Text = bat.Percent is { } p ? $"{p}%" : "—";

        var parts = new List<string>(2);
        if (bat.FullChargeMWh is { } full)
        {
            var cap = bat.DesignMWh is { } design
                ? $"{full / 1000.0:0.0} / {design / 1000.0:0.0} Wh（{bat.HealthPercent:0}%）"
                : $"{full / 1000.0:0.0} Wh（设计容量未知）";
            parts.Add("满充容量 " + cap);
        }
        if (bat.CycleCount is { } cycles)
            parts.Add($"循环 {cycles} 次");

        BatteryDetail.Text = parts.Count > 0 ? string.Join(" · ", parts) : "电池信息不可用";
    }

    private void ApplyTouchpad(bool? enabled)
    {
        _suppressEvents = true;
        TouchpadGestureSwitch.IsEnabled = enabled.HasValue;
        TouchpadGestureSwitch.IsOn = enabled == true;
        if (!enabled.HasValue)
            ToolTipService.SetToolTip(TouchpadGestureSwitch, "未检测到支持边缘手势的触控板设备");
        _suppressEvents = false;
    }

    private void ApplyBroker(BrokerReply snap)
    {
        _suppressEvents = true;
        BrokerBar.IsOpen = !snap.Ok;
        ModeSelector.IsEnabled = snap.Ok;
        ModeSelector.Items.Clear();

        foreach (var mode in PerfModes.All)
        {
            var supported = snap.Ok && PerfModes.IsSupported(snap.SupportedMask, mode);
            var item = new SelectorBarItem { Text = PerfModes.DisplayName(mode), Tag = mode, IsEnabled = supported };
            if (!supported) ToolTipService.SetToolTip(item, "本机固件未提供此模式");
            ModeSelector.Items.Add(item);
        }

        if (snap.Mode is { } cur)
        {
            _currentMode = cur;
            ModeSelector.SelectedItem = ModeSelector.Items.FirstOrDefault(i => Equals(i.Tag, cur));
        }

        FanAlwaysOnValue.Text = snap.FanAlwaysOn switch
        {
            true => "已开启",
            false => "已关闭",
            null => "—",
        };

        StartupSwitch.IsEnabled = snap.Ok && snap.StartupEnabled.HasValue;
        StartupSwitch.IsOn = snap.StartupEnabled == true;
        if (!StartupSwitch.IsEnabled)
            ToolTipService.SetToolTip(StartupSwitch, @"未注册后台提权任务（\myFF\myFF Broker）");

        _suppressEvents = false;
    }

    private async void OnModeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_suppressEvents || sender.SelectedItem?.Tag is not PerfMode mode) return;

        var res = await Task.Run(() => BrokerClient.SetMode(mode));
        if (res.Ok)
        {
            _currentMode = mode;
            FirmwareErrorBar.IsOpen = false;
            return;
        }

        ShowError("固件拒绝写入", $"切换到「{PerfModes.DisplayName(mode)}」失败，返回码 {res.ReturnCode}。已保留原模式。");
        _suppressEvents = true;
        sender.SelectedItem = sender.Items.FirstOrDefault(i => Equals(i.Tag, _currentMode));
        _suppressEvents = false;
    }

    private async void OnTouchpadGestureToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var target = TouchpadGestureSwitch.IsOn;
        var err = await Task.Run(() => TouchpadGestureClient.SetEnabled(target));
        if (err == 0) { FirmwareErrorBar.IsOpen = false; return; }

        _suppressEvents = true;
        TouchpadGestureSwitch.IsOn = !target;
        _suppressEvents = false;
        ShowError("触控板设置失败", $"写入触控板边缘手势失败 (Win32={err})");
    }

    private async void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var target = StartupSwitch.IsOn;
        var res = await Task.Run(() => BrokerClient.SetStartup(target));
        if (res.Ok) { FirmwareErrorBar.IsOpen = false; return; }

        _suppressEvents = true;
        StartupSwitch.IsOn = !target;
        _suppressEvents = false;
        ShowError("开机启动设置失败", $"更新计划任务失败，返回码 {res.ReturnCode}。");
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
        FirmwareErrorBar.Title = title;
        FirmwareErrorBar.Message = message;
        FirmwareErrorBar.IsOpen = true;
    }
}
