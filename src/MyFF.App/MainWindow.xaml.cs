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

    private static readonly (string Label, string FirmwareValue)[] BacklightTimeouts =
    [
        ("5 秒", "5 secs."),
        ("15 秒", "15 secs."),
        ("30 秒", "30 secs."),
        ("1 分钟", "1 min.."),
        ("5 分钟", "5 mins."),
        ("从不", "Never."),
    ];

    private readonly IFirmwareGateway? _firmware;
    private PerfMode? _currentMode;
    private bool _suppressModeChange;
    private bool _suppressToggleWrite;
    private string? _biosPassword;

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

        // Prefer the broker: the UI stays unelevated. Running the app elevated is a dev-only fallback.
        _firmware = BrokerFirmwareGateway.IsAvailable()
            ? new BrokerFirmwareGateway()
            : DirectFirmwareGateway.TryCreate();

        Safe(LoadIdentity);
        Safe(LoadBattery);
        Safe(LoadModes);
        Safe(LoadFirmwareSettings);

        var connected = _firmware is not null;
        BrokerBar.IsOpen = !connected;
        ModeSelector.IsEnabled = connected;
        FanAlwaysOnSwitch.IsEnabled = connected;
        BacklightTimeoutBox.IsEnabled = connected;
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
        foreach (var (label, value) in BacklightTimeouts)
            BacklightTimeoutBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });

        if (_firmware is null)
            return;

        var settings = _firmware.GetSettings().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

        if (settings.TryGetValue("Fan Always On", out var fan))
            FanAlwaysOnSwitch.IsOn = string.Equals(fan.CurrentValue, "Enable", StringComparison.OrdinalIgnoreCase);

        // The firmware reports <-Unknown-> for the backlight timeout, so nothing is preselected.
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

    private async void OnFanAlwaysOnToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleWrite || _firmware is null)
            return;

        var value = FanAlwaysOnSwitch.IsOn ? "Enable" : "Disable";
        var result = await WriteSettingAsync("Fan Always On", value);
        if (result.Ok)
            return;

        // Firmware refused: put the switch back where it was and say why.
        LogLine("fan write failed", $"rc={result.ReturnCode} error={result.Error ?? "-"}");
        _suppressToggleWrite = true;
        FanAlwaysOnSwitch.IsOn = !FanAlwaysOnSwitch.IsOn;
        _suppressToggleWrite = false;
        ShowWriteFailure("风扇常转", result.ReturnCode);
    }

    private async void OnBacklightTimeoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggleWrite || _firmware is null || BacklightTimeoutBox.SelectedItem is not ComboBoxItem item)
            return;

        if (item.Tag is not string raw)
            return;

        var result = await WriteSettingAsync("Keyboard Backlight Timeout", raw);
        if (result.Ok)
            return;

        _suppressToggleWrite = true;
        BacklightTimeoutBox.SelectedItem = null;
        _suppressToggleWrite = false;
        ShowWriteFailure("键盘背光超时", result.ReturnCode);
    }

    /// <summary>
    /// Writes a named setting, asking for the BIOS setup password the first time the firmware says
    /// Access Denied (return code 6). The password lives in memory for this session only.
    /// </summary>
    private async Task<FirmwareResult<bool>> WriteSettingAsync(string name, string value)
    {
        if (_firmware is null)
            return FirmwareResult<bool>.Failure(BrokerResponse.RoundTripError, "no firmware gateway");

        var attempt = _firmware.SetSetting(name, value, _biosPassword);
        if (attempt.Ok || attempt.ReturnCode != 6)
            return attempt;

        var password = await AskBiosPasswordAsync();
        if (password is null)
            return attempt;

        _biosPassword = password;
        return _firmware.SetSetting(name, value, _biosPassword);
    }

    private async Task<string?> AskBiosPasswordAsync()
    {
        var box = new PasswordBox
        {
            PlaceholderText = "BIOS Setup 密码",
            PasswordRevealMode = PasswordRevealMode.Peek,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "需要 BIOS Setup 密码",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "这台机器的固件要求管理员密码才能修改设置。密码只保留在本次运行中，不写入磁盘。", TextWrapping = TextWrapping.Wrap },
                    box,
                },
            },
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary && box.Password.Length > 0 ? box.Password : null;
    }

    private void ShowWriteFailure(string setting, uint returnCode)
    {
        FirmwareErrorBar.Title = "固件拒绝写入";
        FirmwareErrorBar.Message = returnCode == 6
            ? $"「{setting}」写入被固件拒绝（返回码 6，Access Denied）：需要 BIOS Setup 密码或密码不正确。"
            : $"「{setting}」写入失败，返回码 {returnCode}。";
        FirmwareErrorBar.IsOpen = true;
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
