using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MyFF.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Security.Credentials.UI;

namespace MyFF.App;

public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static readonly HashSet<string> CommonBiosNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Fan Always On", "Keyboard Backlight Timeout", "Adaptive Battery Extender",
        "Launch Hotkeys without Fn Keypress", "Wake when Lid is Opened",
        "Power On When Lid is Opened", "Integrated Camera", "Fast Boot",
    };

    private static readonly Dictionary<string, (string Title, string Desc)> KnownLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Fan Always On"] = ("风扇常转", "关闭时按温度自动控制，更改需重启生效"),
        ["Keyboard Backlight Timeout"] = ("键盘背光超时", "无操作后自动熄灭背光，更改需重启生效"),
        ["Adaptive Battery Extender"] = ("自适应电池延寿", "长期插电时智能保护电池寿命"),
        ["Launch Hotkeys without Fn Keypress"] = ("免按 Fn 触发热键", "切换顶部功能键默认行为（热键 / F1-F12）"),
        ["Wake when Lid is Opened"] = ("开盖唤醒", "睡眠状态下打开屏幕自动唤醒"),
        ["Power On When Lid is Opened"] = ("开盖自动开机", "关机状态下打开屏幕自动开机"),
        ["Integrated Camera"] = ("内置摄像头", "固件级启用或禁用内置摄像头"),
        ["Fast Boot"] = ("快速启动", "缩短开机自检时间，排障进 BIOS 时可临时关闭"),
    };

    private readonly Dictionary<PerfMode, (Button Btn, TextBlock Title)> _modeTiles = new();
    private List<BiosEntry> _allBios = [];
    private PerfMode? _currentMode;
    private string _maskedSerial = "—", _rawSerial = string.Empty;
    private bool _serialRevealed, _suppressEvents, _setupPasswordRequired, _biosLoaded, _dangerUnlocked;
    private string? _biosPassword;

    public MainWindow()
    {
        InitializeComponent();

        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "myff.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        ApplyInitialBounds();

        VersionText.Text = "1.0.0";
        _ = LoadAllAsync();
    }

    public void BringToForeground()
    {
        if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
            p.Restore();

        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void ApplyInitialBounds()
    {
        var scale = Content?.XamlRoot?.RasterizationScale ?? 0;
        if (scale <= 0)
        {
            var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            scale = dpi == 0 ? 1.0 : dpi / 96.0;
        }

        // ResizeClient sets the exact inner client area so non-client borders never clip bottom rows.
        var w = (int)Math.Round(790 * scale);
        var h = (int)Math.Round(460 * scale);
        AppWindow.ResizeClient(new SizeInt32(w, h));

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)Math.Round(700 * scale);
            p.PreferredMinimumHeight = (int)Math.Round(420 * scale);
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var sz = AppWindow.Size;
        AppWindow.Move(new PointInt32(
            area.X + Math.Max(0, (area.Width - sz.Width) / 2),
            area.Y + Math.Max(0, (area.Height - sz.Height) / 2)));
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

        SpecCpu.Text = string.IsNullOrWhiteSpace(info.Cpu)
            ? "—"
            : info.Cpu.Replace("Intel(R) Core(TM) ", "", StringComparison.OrdinalIgnoreCase)
                      .Replace("Intel(R) ", "", StringComparison.OrdinalIgnoreCase)
                      .Trim();
        SpecRam.Text = info.TotalMemoryMb > 0 ? $"{(int)Math.Ceiling(info.TotalMemoryMb / 1024.0)} GB" : "—";
        SpecBios.Text = string.IsNullOrWhiteSpace(info.BiosVersion) ? "—" : info.BiosVersion.Replace("Ver.", "").Trim();

        _rawSerial = info.RawSerialNumber;
        _maskedSerial = string.IsNullOrWhiteSpace(info.SerialNumber) ? "—" : info.SerialNumber;
        SpecSerial.Text = _maskedSerial;
        SpecSerialBtn.IsEnabled = !string.IsNullOrEmpty(_rawSerial);
    }

    private void OnSerialClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_rawSerial)) return;

        _serialRevealed = !_serialRevealed;
        SpecSerial.Text = _serialRevealed ? _rawSerial : _maskedSerial;

        if (_serialRevealed)
        {
            var pkg = new DataPackage();
            pkg.SetText(_rawSerial);
            Clipboard.SetContent(pkg);
        }
    }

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
        UpdateBanners();
        _setupPasswordRequired = snap.SetupPasswordSet;
        BuildModeGrid(snap);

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
            var title = new TextBlock { Text = PerfModes.DisplayName(mode), FontSize = 13, FontWeight = FontWeights.SemiBold };
            var sub = new TextBlock { Text = ModeHint(mode), Style = descStyle };
            var btn = new Button { Style = tileStyle, Content = new StackPanel { Spacing = 3, Children = { title, sub } }, Tag = mode, IsEnabled = snap.Ok };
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
        var res = Application.Current.Resources;
        var accentBorder = (Brush)res["AccentFillColorDefaultBrush"];
        var accentText = (Brush)res["AccentTextFillColorPrimaryBrush"];
        var defaultBorder = (Brush)res["CardStrokeColorDefaultBrush"];
        var defaultText = (Brush)res["TextFillColorPrimaryBrush"];
        var defaultBg = (Brush)res["CardBackgroundFillColorDefaultBrush"];
        var activeBg = (Brush)res["SubtleFillColorSecondaryBrush"];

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

    private async void OnNavChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var isSys = Equals(sender.SelectedItem?.Tag, "sys");
        ControlPane.Visibility = isSys ? Visibility.Collapsed : Visibility.Visible;
        SystemPane.Visibility = isSys ? Visibility.Visible : Visibility.Collapsed;

        if (isSys && !_biosLoaded)
            await LoadAllBiosAsync();
    }

    private async Task LoadAllBiosAsync()
    {
        _biosLoaded = true;
        BiosLoadingRing.Visibility = Visibility.Visible;
        BiosLoadingRing.IsActive = true;

        _allBios = await Task.Run(BrokerClient.GetAllBiosSettings);

        BiosLoadingRing.IsActive = false;
        BiosLoadingRing.Visibility = Visibility.Collapsed;

        BiosSearchBox.PlaceholderText = $"筛选 BIOS 设置（共 {_allBios.Count} 项）";
        RenderBiosCategories(BiosSearchBox.Text);
    }

    private void OnBiosSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_biosLoaded)
            RenderBiosCategories(BiosSearchBox.Text);
    }

    private void RenderBiosCategories(string? query)
    {
        BiosCategoriesPanel.Children.Clear();
        var q = query?.Trim() ?? string.Empty;
        var hasQuery = q.Length > 0;

        var filtered = hasQuery
            ? _allBios.Where(x =>
                x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Path.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (KnownLabels.TryGetValue(x.Name, out var lb) && lb.Title.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList()
            : _allBios;

        var groups = new List<(string Header, bool Open, bool Danger, List<BiosEntry> Items)>();

        var common = filtered.Where(x => CommonBiosNames.Contains(x.Name) && !x.IsDangerous).ToList();
        if (common.Count > 0)
            groups.Add(($"常用固件设置（{common.Count}）", true, false, common));

        var danger = filtered.Where(x => x.IsDangerous).ToList();
        foreach (var g in filtered.Where(x => !CommonBiosNames.Contains(x.Name) && !x.IsDangerous)
            .GroupBy(x => NormalizeCategory(x.Path)).OrderBy(g => g.Key))
            groups.Add(($"{g.Key}（{g.Count()}）", hasQuery, false, g.ToList()));

        if (danger.Count > 0)
        {
            var tag = _dangerUnlocked ? "已解锁" : "需 Windows Hello 解锁";
            groups.Add(($"高危与不可逆设置（{danger.Count} · {tag}）", hasQuery || _dangerUnlocked, true, danger));
        }

        var res = Application.Current.Resources;
        var cardStyle = (Style)res["Card"];
        var titleStyle = (Style)res["CardTitle"];
        var descStyle = (Style)res["CardDescription"];
        var mutedStyle = (Style)res["Muted"];

        foreach (var (header, open, isDanger, items) in groups)
        {
            var stack = new StackPanel { Spacing = 6 };
            foreach (var entry in items)
                stack.Children.Add(BuildBiosRow(entry, isDanger, cardStyle, titleStyle, descStyle, mutedStyle));

            BiosCategoriesPanel.Children.Add(new Expander
            {
                Header = header,
                IsExpanded = open,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = stack,
            });
        }
    }

    private static string NormalizeCategory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "其他";
        var seg = path.Trim('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return seg.Length == 0 ? "其他" : seg[0] switch
        {
            "Advanced" => seg.Length > 1 ? $"高级 · {seg[1]}" : "高级",
            "Main" => "主板与系统信息",
            "Security" => "安全",
            "Boot Options" => "启动项",
            "Power" => "电源",
            _ => string.Join(" · ", seg),
        };
    }

    private UIElement BuildBiosRow(BiosEntry entry, bool isDanger, Style cardStyle, Style titleStyle, Style descStyle, Style mutedStyle)
    {
        var hasLabel = KnownLabels.TryGetValue(entry.Name, out var known);
        var titleText = hasLabel ? known.Title : entry.Name;
        var descText = hasLabel
            ? known.Desc
            : string.Join(" · ", new[]
            {
                entry.IsReadOnly ? "只读" : "可写",
                entry.RequiresPhysicalPresence ? "下次开机需人工确认" : null,
                isDanger && !entry.IsReadOnly && !_dangerUnlocked ? "高危受保护" : null,
            }.Where(s => s is not null));

        var canEdit = !entry.IsReadOnly && (!isDanger || _dangerUnlocked);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = titleText, Style = titleStyle, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(descText))
            left.Children.Add(new TextBlock { Text = descText, Style = descStyle });
        grid.Children.Add(left);

        FrameworkElement control;
        if (entry.IsBooleanToggle)
        {
            var onVal = entry.PossibleValues.First(v => v.StartsWith("Enable", StringComparison.OrdinalIgnoreCase));
            var offVal = entry.PossibleValues.First(v => v.StartsWith("Disable", StringComparison.OrdinalIgnoreCase));
            var sw = new ToggleSwitch
            {
                OnContent = "", OffContent = "", MinWidth = 0,
                IsOn = string.Equals(entry.CurrentValue, onVal, StringComparison.OrdinalIgnoreCase),
                IsEnabled = canEdit,
            };
            bool localSuppress = false;
            sw.Toggled += async (_, _) =>
            {
                if (localSuppress) return;
                var target = sw.IsOn;
                if (!await WriteBiosEntryAsync(entry, target ? onVal : offVal))
                {
                    localSuppress = true; sw.IsOn = !target; localSuppress = false;
                }
            };
            control = sw;
        }
        else if (entry.PossibleValues.Length > 1)
        {
            var cb = new ComboBox { MinWidth = 112, IsEnabled = canEdit, PlaceholderText = "—" };
            int curIdx = -1;
            for (int i = 0; i < entry.PossibleValues.Length; i++)
            {
                var raw = entry.PossibleValues[i];
                cb.Items.Add(new ComboBoxItem { Content = FormatOptionLabel(entry.Name, raw), Tag = raw });
                if (string.Equals(raw, entry.CurrentValue, StringComparison.OrdinalIgnoreCase)) curIdx = i;
            }
            cb.SelectedIndex = curIdx;
            int prevIdx = curIdx;
            bool localSuppress = false;
            cb.SelectionChanged += async (_, _) =>
            {
                if (localSuppress || cb.SelectedIndex < 0 || cb.SelectedIndex == prevIdx) return;
                var idx = cb.SelectedIndex;
                if (await WriteBiosEntryAsync(entry, entry.PossibleValues[idx])) prevIdx = idx;
                else { localSuppress = true; cb.SelectedIndex = prevIdx; localSuppress = false; }
            };
            control = cb;
        }
        else
        {
            control = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.CurrentValue) ? "—" : entry.CurrentValue,
                Style = mutedStyle, VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis,
            };
        }

        if (!canEdit && !entry.IsReadOnly && isDanger)
            ToolTipService.SetToolTip(control, "高危或不可逆设置，请先通过 Windows Hello 解锁");
        else if (entry.IsReadOnly)
            ToolTipService.SetToolTip(control, "固件只读项");

        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return new Border { Style = cardStyle, Padding = new Thickness(12, 9, 12, 9), Child = grid };
    }

    private static string FormatOptionLabel(string name, string raw)
    {
        if (string.Equals(name, "Keyboard Backlight Timeout", StringComparison.OrdinalIgnoreCase))
            foreach (var (label, fw) in BrokerReply.BacklightTimeouts)
                if (string.Equals(fw, raw, StringComparison.OrdinalIgnoreCase)) return label;
        return raw;
    }

    private async Task<bool> WriteBiosEntryAsync(BiosEntry entry, string newValue)
    {
        var pw = await EnsureBiosPasswordAsync();
        if (pw is null) return false;

        var res = await Task.Run(() => BrokerClient.SetBiosByName(entry.Name, newValue, pw));
        if (res.Ok)
        {
            ErrorBar.IsOpen = false;
            RebootBar.IsOpen = true;
            UpdateBanners();
            var idx = _allBios.IndexOf(entry);
            if (idx >= 0) _allBios[idx] = entry with { CurrentValue = newValue };
            return true;
        }

        if (res.ReturnCode == 6)
        {
            _biosPassword = null;
            ShowError("固件拒绝写入", $"「{entry.Name}」写入失败（返回码 6）：密码错误或已触发 3 次失败锁定，请核对密码或在重启后再试。");
        }
        else
        {
            ShowError("固件拒绝写入", $"「{entry.Name}」写入失败，返回码 {res.ReturnCode}。");
        }
        return false;
    }

    private async void OnHelloUnlockClicked(object sender, RoutedEventArgs e)
    {
        if (_dangerUnlocked)
        {
            _dangerUnlocked = false;
            HelloIcon.Glyph = "\uE72E";
            HelloText.Text = "解锁高危项";
            RenderBiosCategories(BiosSearchBox.Text);
            return;
        }

        try
        {
            var avail = await UserConsentVerifier.CheckAvailabilityAsync();
            if (avail != UserConsentVerifierAvailability.Available)
            {
                ShowError("Windows Hello 不可用", $"本机未就绪 Windows Hello（状态：{avail}），高危与不可逆 BIOS 项保持只读保护。");
                return;
            }

            var result = await UserConsentVerifier.RequestVerificationAsync("验证身份以解锁高危与不可逆 BIOS 设置");
            if (result == UserConsentVerificationResult.Verified)
            {
                _dangerUnlocked = true;
                HelloIcon.Glyph = "\uE785";
                HelloText.Text = "重新锁定";
                ErrorBar.IsOpen = false;
                UpdateBanners();
                RenderBiosCategories(BiosSearchBox.Text);
            }
            else if (result != UserConsentVerificationResult.Canceled)
            {
                ShowError("身份验证未通过", $"Windows Hello 验证结果：{result}。");
            }
        }
        catch (Exception ex)
        {
            ShowError("Windows Hello 调用失败", ex.Message);
        }
    }

    private async void OnModeTileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PerfMode mode } || mode == _currentMode) return;

        var prev = _currentMode;
        _currentMode = mode;
        UpdateModeSelection();

        var res = await Task.Run(() => BrokerClient.SetMode(mode));
        if (res.Ok) { ErrorBar.IsOpen = false; UpdateBanners(); return; }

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
        if (err == 0) { ErrorBar.IsOpen = false; UpdateBanners(); return; }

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
        if (res.Ok) { ErrorBar.IsOpen = false; UpdateBanners(); return; }

        _suppressEvents = true;
        StartupSwitch.IsOn = !target;
        _suppressEvents = false;
        ShowError("开机启动设置失败", $"更新计划任务失败，返回码 {res.ReturnCode}。");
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

    private async void OnInstallBrokerClicked(object sender, RoutedEventArgs e)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "MyFF.Broker.exe");
        if (!File.Exists(bundled))
        {
            ShowError("缺少后台服务组件", "未在应用目录找到 MyFF.Broker.exe。");
            return;
        }

        InstallBrokerBtn.IsEnabled = false;
        try
        {
            var src = bundled.Replace("'", "''");
            var script =
                "$ErrorActionPreference='Stop';" +
                "$dir=Join-Path $env:ProgramData 'myFF'; New-Item -ItemType Directory -Force -Path $dir|Out-Null;" +
                "$dst=Join-Path $dir 'MyFF.Broker.exe';" +
                "Stop-ScheduledTask -TaskName 'myFF Broker' -TaskPath '\\myFF\\' -ErrorAction SilentlyContinue;" +
                "Get-Process MyFF.Broker -ErrorAction SilentlyContinue|Stop-Process -Force; Start-Sleep -Milliseconds 300;" +
                $"Copy-Item -LiteralPath '{src}' -Destination $dst -Force;" +
                "$u=[Security.Principal.WindowsIdentity]::GetCurrent().Name;" +
                "$a=New-ScheduledTaskAction -Execute $dst;" +
                "$t=New-ScheduledTaskTrigger -AtLogOn -User $u;" +
                "$p=New-ScheduledTaskPrincipal -UserId $u -LogonType Interactive -RunLevel Highest;" +
                "$s=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero);" +
                "Register-ScheduledTask -TaskName 'myFF Broker' -TaskPath '\\myFF\\' -Action $a -Trigger $t -Principal $p -Settings $s -Description 'myFF privileged broker' -Force|Out-Null;" +
                "Start-ScheduledTask -TaskName 'myFF Broker' -TaskPath '\\myFF\\'";

            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {encoded}",
                Verb = "runas",
                UseShellExecute = true,
            });
            if (proc is not null)
                await proc.WaitForExitAsync();

            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(350);
                var snap = await Task.Run(BrokerClient.GetSnapshot);
                if (snap.Ok)
                {
                    ApplyBroker(snap);
                    _biosLoaded = false;
                    if (SystemPane.Visibility == Visibility.Visible)
                        await LoadAllBiosAsync();
                    return;
                }
            }

            ShowError("后台服务未响应", "计划任务已尝试注册，但仍未能连接到后台服务。");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User cancelled UAC prompt
        }
        catch (Exception ex)
        {
            ShowError("启用后台服务失败", ex.Message);
        }
        finally
        {
            InstallBrokerBtn.IsEnabled = true;
        }
    }

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args) => UpdateBanners();

    private void UpdateBanners() =>
        BannerStack.Visibility = BrokerBar.IsOpen || RebootBar.IsOpen || ErrorBar.IsOpen
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void ShowError(string title, string message)
    {
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
        UpdateBanners();
    }
}
