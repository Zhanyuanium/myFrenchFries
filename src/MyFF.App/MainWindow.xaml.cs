using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MyFF.Core;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace MyFF.App;

public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private readonly IFirmwareGateway? _firmware;
    private PerfMode? _currentMode;
    private bool _suppressModeChange;
    private bool _suppressTouchpadToggle;
    private bool _suppressStartupToggle;

    public MainWindow()
    {
        InitializeComponent();

        // Fluent chrome: one Mica surface behind title bar and content.
        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "myff.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        // Prefer the broker: the UI stays unelevated. Running the app elevated is a dev-only fallback.
        _firmware = BrokerFirmwareGateway.IsAvailable()
            ? new BrokerFirmwareGateway()
            : DirectFirmwareGateway.TryCreate();

        Safe(LoadIdentity);
        Safe(LoadBattery);
        Safe(LoadModes);
        Safe(LoadFirmwareSettings);
        Safe(LoadTouchpadGesture);
        Safe(LoadStartup);

        var connected = _firmware is not null;
        BrokerBar.IsOpen = !connected;
        ModeSelector.IsEnabled = connected;
        VersionText.Text = "myFF 0.1.0";

        LogDiagnostics(connected);
    }

    /// <summary>
    /// 720×620 <em>layout</em> units, centred. Sizing has to wait for the first activation: before the
    /// window exists, GetDpiForWindow reports 96 and the result is half-size on a 200% display.
    /// </summary>
    public void ApplyInitialBounds()
    {
        var scale = Content?.XamlRoot?.RasterizationScale ?? 0;
        if (scale <= 0)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var dpi = GetDpiForWindow(hwnd);
            scale = dpi == 0 ? 1.0 : dpi / 96.0;
        }

        var width = (int)Math.Round(720 * scale);
        var height = (int)Math.Round(620 * scale);
        AppWindow.Resize(new SizeInt32(width, height));

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new PointInt32(
            area.X + Math.Max(0, (area.Width - width) / 2),
            area.Y + Math.Max(0, (area.Height - height) / 2)));
    }

    /// <summary>The window must open even when a data source is missing; each loader fails alone.</summary>
    private static void Safe(Action load)
    {
        try
        {
            load();
        }
        catch (Exception ex)
        {
            LogLine("loader failed", ex.ToString());
        }
    }

    private void LoadIdentity()
    {
        var info = DeviceInfoReader.Read();
        DeviceName.Text = string.IsNullOrWhiteSpace(info.Model) ? "未知机型" : info.Model;
        DeviceSpec.Text = string.Join(" · ",
            new[]
            {
                info.Cpu,
                info.TotalMemoryMb > 0 ? $"{(int)Math.Ceiling(info.TotalMemoryMb / 1024.0)} GB" : null,
            }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var bios = string.IsNullOrWhiteSpace(info.BiosVersion) ? "未知" : info.BiosVersion;
        DeviceFirmware.Text = $"BIOS {bios} · 序列号 {info.SerialNumber}";
    }

    private void LoadBattery()
    {
        var battery = BatteryInfo.Read();
        BatteryState.Text = battery.OnAc ? "已接通电源" : "使用电池";
        BatteryPercent.Text = battery.Percent is { } p ? $"{p}%" : "—";

        var parts = new List<string>();
        if (battery.FullChargeMWh is { } full)
        {
            var text = $"{full / 1000.0:0.0}";
            if (battery.DesignMWh is { } design)
                text += $" / {design / 1000.0:0.0} Wh（{battery.HealthPercent:0}%）";
            else
                text += " Wh（设计容量未知）";
            parts.Add("满充容量 " + text);
        }

        if (battery.CycleCount is { } cycles)
            parts.Add($"循环 {cycles} 次");

        BatteryDetail.Text = parts.Count > 0 ? string.Join(" · ", parts) : "电池信息不可用";
    }

    private void LoadModes()
    {
        var supported = _firmware?.ReadSupportedModes();
        var supportedSet = supported is { Ok: true, Value: not null }
            ? supported.Value.Value.ToHashSet()
            : [];

        _suppressModeChange = true;
        ModeSelector.Items.Clear();

        foreach (var mode in PerfModes.All)
        {
            var item = new SelectorBarItem
            {
                Text = PerfModes.DisplayName(mode),
                Tag = mode,
                IsEnabled = supportedSet.Contains(mode),
            };

            if (!item.IsEnabled)
                ToolTipService.SetToolTip(item, "本机固件未提供此模式");

            ModeSelector.Items.Add(item);
        }

        var current = _firmware?.ReadMode();
        if (current is { Ok: true, Value: { } currentMode })
        {
            _currentMode = currentMode;
            ModeSelector.SelectedItem = ModeSelector.Items
                .FirstOrDefault(i => Equals(i.Tag, currentMode));
        }

        _suppressModeChange = false;
    }

    private void LoadFirmwareSettings()
    {
        if (_firmware is null)
            return;

        var settings = _firmware.GetSettings().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

        if (settings.TryGetValue("Fan Always On", out var fan))
        {
            FanAlwaysOnValue.Text = fan.CurrentValue switch
            {
                var v when string.Equals(v, "Enable", StringComparison.OrdinalIgnoreCase) => "已开启",
                var v when string.Equals(v, "Disable", StringComparison.OrdinalIgnoreCase) => "已关闭",
                var v when !string.IsNullOrWhiteSpace(v) => v,
                _ => "—",
            };
        }

        if (settings.TryGetValue("Keyboard Backlight Timeout", out var kbd) &&
            !string.IsNullOrWhiteSpace(kbd.CurrentValue) &&
            !string.Equals(kbd.CurrentValue, "<-Unknown->", StringComparison.OrdinalIgnoreCase))
        {
            BacklightTimeoutValue.Text = kbd.CurrentValue;
        }
    }

    private void LoadTouchpadGesture()
    {
        var result = TouchpadGestureClient.GetEnabled();
        if (!result.Ok)
        {
            TouchpadGestureSwitch.IsEnabled = false;
            ToolTipService.SetToolTip(TouchpadGestureSwitch, result.Error ?? "不可用");
            return;
        }

        _suppressTouchpadToggle = true;
        TouchpadGestureSwitch.IsOn = result.Value;
        TouchpadGestureSwitch.IsEnabled = true;
        _suppressTouchpadToggle = false;
    }

    private void OnTouchpadGestureToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressTouchpadToggle)
            return;

        var target = TouchpadGestureSwitch.IsOn;
        var result = TouchpadGestureClient.SetEnabled(target);
        if (result.Ok)
        {
            FirmwareErrorBar.IsOpen = false;
            return;
        }

        LogLine("touchpad gesture write failed", $"win32={result.Win32Error} error={result.Error ?? "-"}");
        _suppressTouchpadToggle = true;
        TouchpadGestureSwitch.IsOn = !target;
        _suppressTouchpadToggle = false;

        FirmwareErrorBar.Title = "触控板设置失败";
        FirmwareErrorBar.Message = result.Error ?? $"写入触控板边缘手势失败 (Win32={result.Win32Error})";
        FirmwareErrorBar.IsOpen = true;
    }

    private void LoadStartup()
    {
        var enabled = _firmware?.GetStartupEnabled();
        if (enabled is not { } value)
        {
            StartupSwitch.IsEnabled = false;
            ToolTipService.SetToolTip(StartupSwitch, "未注册后台提权任务（\\myFF\\myFF Broker）");
            return;
        }

        _suppressStartupToggle = true;
        StartupSwitch.IsOn = value;
        StartupSwitch.IsEnabled = true;
        _suppressStartupToggle = false;
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressStartupToggle || _firmware is null)
            return;

        var target = StartupSwitch.IsOn;
        var result = _firmware.SetStartupEnabled(target);
        if (result.Ok)
        {
            FirmwareErrorBar.IsOpen = false;
            return;
        }

        LogLine("startup toggle failed", $"rc={result.ReturnCode} error={result.Error ?? "-"}");
        _suppressStartupToggle = true;
        StartupSwitch.IsOn = !target;
        _suppressStartupToggle = false;

        FirmwareErrorBar.Title = "开机启动设置失败";
        FirmwareErrorBar.Message = result.Error ?? $"更新计划任务失败，返回码 {result.ReturnCode}。";
        FirmwareErrorBar.IsOpen = true;
    }

    private void OnDocsClicked(object sender, RoutedEventArgs e)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var doc = Path.Combine(dir.FullName, "docs", "bios-protocol.md");
            if (File.Exists(doc))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = doc,
                    UseShellExecute = true,
                });
                return;
            }
            dir = dir.Parent;
        }
    }

    private void OnModeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_suppressModeChange)
            return;

        if (sender.SelectedItem?.Tag is not PerfMode mode || _firmware is null)
            return;

        var result = _firmware.SetMode(mode);
        if (result.Ok)
        {
            _currentMode = mode;
            FirmwareErrorBar.IsOpen = false;
            return;
        }

        FirmwareErrorBar.Title = "固件拒绝写入";
        FirmwareErrorBar.Message =
            $"切换到「{PerfModes.DisplayName(mode)}」失败，返回码 {result.ReturnCode}。已保留原模式。";
        FirmwareErrorBar.IsOpen = true;

        _suppressModeChange = true;
        sender.SelectedItem = sender.Items.FirstOrDefault(i => Equals(i.Tag, _currentMode));
        _suppressModeChange = false;
    }

    private void LogDiagnostics(bool connected)
    {
        var isAdmin = new System.Security.Principal.WindowsPrincipal(
            System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        LogLine("startup",
            $"admin={isAdmin} gateway={_firmware?.GetType().Name ?? "none"} connected={connected} " +
            $"biosError={HpBiosCommandClient.LastInitError ?? "-"} invokeError={HpBiosCommandClient.LastInvokeError ?? "-"}");
    }

    private static void LogLine(string stage, string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "myff-startup.log"),
                $"[{DateTime.Now:O}] {stage} {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never break the window.
        }
    }
}
