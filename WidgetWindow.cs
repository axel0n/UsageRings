using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace UsageRings;

/// <summary>
/// Compact desktop widget: a translucent rounded card with Activity-style rings and a
/// minimal legend. It stays below all windows, survives Win+D, and has no taskbar or Alt+Tab entry.
/// </summary>
public class WidgetWindow : Window
{
    const double Radius = 20;
    const double ShadowMargin = 12;
    static readonly bool TestMode = Environment.GetEnvironmentVariable("U4C_TEST") == "1";

    readonly Settings _settings = Settings.Load();
    readonly DispatcherTimer _refreshTimer = new();
    readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    readonly Border _card = new();
    readonly Grid _ringHost = new() { Width = 64, Height = 64 };
    readonly Path _logo = new();
    readonly StackPanel _legend = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _status = new();
    readonly ToolTip _tip = new();

    readonly Dictionary<string, Ring> _rings = new();
    string _ringKey = "";

    UsageSnapshot? _last;
    bool _fetching;
    bool _light;

    static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI");
    static readonly FontFamily Text = new("Segoe UI Variable Text, Segoe UI");

    Brush Primary => _light ? new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F)) : Brushes.White;
    Brush Secondary => new SolidColorBrush(_light ? Color.FromArgb(140, 0, 0, 0) : Color.FromArgb(140, 255, 255, 255));

    public WidgetWindow()
    {
        Title = "UsageRings";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = Text;
        UseLayoutRounding = true;
        Topmost = TestMode;

        Left = _settings.Left ?? 0;
        Top = _settings.Top ?? 0;

        Content = BuildLayout();
        ApplyTheme();
        ContextMenu = BuildMenu();
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 600);
        ToolTipOpening += (_, _) => _tip.Content = TooltipText();

        MouseLeftButtonDown += (_, e) =>
        {
            if (_settings.Locked || e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { }
            _settings.Left = Left;
            _settings.Top = Top;
            _settings.Save();
            SendToBottom();
        };

        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
                Dispatcher.BeginInvoke(() => { ApplyTheme(); Render(animate: false); });
        };

        SizeChanged += (_, _) => EnsureOnScreen();

        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        _tickTimer.Tick += (_, _) => Render(animate: false);
        Loaded += async (_, _) =>
        {
            EnsureOnScreen();
            _tickTimer.Start();
            await RefreshAsync();
        };
    }

    // ---- Layout ----------------------------------------------------------------------

    UIElement BuildLayout()
    {
        // Small Claude-orange spark in the middle of the rings.
        _logo.Data = SparkGeometry();
        _logo.Stroke = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57));
        _logo.StrokeThickness = 1.7;
        _logo.StrokeStartLineCap = _logo.StrokeEndLineCap = PenLineCap.Round;
        _logo.Width = _logo.Height = 12;
        _logo.Stretch = Stretch.None;
        _logo.HorizontalAlignment = HorizontalAlignment.Center;
        _logo.VerticalAlignment = VerticalAlignment.Center;

        _legend.Margin = new Thickness(14, 0, 0, 0);
        _legend.Width = 112;

        var body = new StackPanel { Orientation = Orientation.Horizontal };
        body.Children.Add(_ringHost);
        body.Children.Add(_legend);

        _status.FontSize = 10;
        _status.TextWrapping = TextWrapping.Wrap;
        _status.MaxWidth = 190;
        _status.Margin = new Thickness(0, 8, 0, 0);
        _status.Visibility = Visibility.Collapsed;

        var stack = new StackPanel();
        stack.Children.Add(body);
        stack.Children.Add(_status);

        _card.CornerRadius = new CornerRadius(Radius);
        _card.BorderThickness = new Thickness(0.75);
        _card.Padding = new Thickness(14, 13, 16, 13);
        _card.Margin = new Thickness(ShadowMargin);
        _card.Child = stack;
        _card.Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.28 };
        return _card;
    }

    static Geometry SparkGeometry()
    {
        var g = new GeometryGroup();
        var c = new Point(6, 6);
        for (int i = 0; i < 6; i++)
        {
            double a = i * Math.PI / 6;
            var d = new Vector(Math.Cos(a), Math.Sin(a));
            g.Children.Add(new LineGeometry(c - d * 5, c + d * 5));
        }
        g.Freeze();
        return g;
    }

    void ApplyTheme()
    {
        _light = ReadLightTheme();

        // A vertical gradient gives the card a subtle glassy depth without any rectangular backdrop.
        _card.Background = _light
            ? new LinearGradientBrush(Color.FromArgb(232, 252, 252, 253), Color.FromArgb(222, 242, 242, 245), 90)
            : new LinearGradientBrush(Color.FromArgb(214, 44, 44, 48), Color.FromArgb(222, 28, 28, 31), 90);
        _card.BorderBrush = new SolidColorBrush(_light ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(34, 255, 255, 255));
        _status.Foreground = new SolidColorBrush(_light ? Color.FromRgb(0xC2, 0x41, 0x0C) : Color.FromRgb(0xFF, 0xB0, 0x7A));

        var res = Application.Current.Resources;
        res["MenuBg"] = new SolidColorBrush(_light ? Color.FromRgb(0xF7, 0xF7, 0xF9) : Color.FromRgb(0x2A, 0x2A, 0x2E));
        res["MenuBorder"] = new SolidColorBrush(_light ? Color.FromArgb(30, 0, 0, 0) : Color.FromArgb(30, 255, 255, 255));
        res["MenuFg"] = Primary;
        res["MenuHover"] = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
    }

    static bool ReadLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
    }

    // ---- Menu ------------------------------------------------------------------------

    ContextMenu BuildMenu()
    {
        Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(MenuStyles));

        var menu = new ContextMenu();

        MenuItem Item(string header, Action onClick, bool checkable = false, bool isChecked = false)
        {
            var mi = new MenuItem { Header = header, IsCheckable = checkable, IsChecked = isChecked };
            mi.Click += (_, _) => onClick();
            return mi;
        }

        var refresh = Item("Refresh Now", async () => await RefreshAsync());
        var open = Item("Open Usage on claude.ai", () =>
            Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true }));

        MenuItem interval = null!;
        interval = Item("", async () =>
        {
            int[] steps = [1, 2, 5, 10];
            int idx = Array.IndexOf(steps, _settings.RefreshMinutes);
            _settings.RefreshMinutes = steps[(idx + 1) % steps.Length];
            _settings.Save();
            interval.Header = IntervalLabel();
            await RefreshAsync();
        });
        interval.Header = IntervalLabel();
        interval.StaysOpenOnClick = true;

        MenuItem lockPos = null!;
        lockPos = Item("Lock Position", () => { _settings.Locked = lockPos.IsChecked; _settings.Save(); }, true, _settings.Locked);

        MenuItem startup = null!;
        startup = Item("Start with Windows", () =>
        {
            try { Settings.StartWithWindows = startup.IsChecked; }
            catch (Exception ex) { ShowStatus("Couldn't change startup setting: " + ex.Message); }
        }, true);
        menu.Opened += (_, _) => startup.IsChecked = Settings.StartWithWindows;

        var quit = Item("Quit", () => Application.Current.Shutdown());

        foreach (var x in new Control[] { refresh, open, new Separator(), interval, lockPos, startup, new Separator(), quit })
            menu.Items.Add(x);
        menu.Closed += (_, _) => SendToBottom();
        return menu;
    }

    string IntervalLabel() => $"Refresh Every {_settings.RefreshMinutes} min  ›";

    const string MenuStyles = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style TargetType="ContextMenu">
            <Setter Property="HasDropShadow" Value="False"/>
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ContextMenu">
                  <Border Margin="10" Padding="5" CornerRadius="10"
                          Background="{DynamicResource MenuBg}" BorderBrush="{DynamicResource MenuBorder}" BorderThickness="1">
                    <Border.Effect><DropShadowEffect BlurRadius="18" ShadowDepth="3" Opacity="0.3"/></Border.Effect>
                    <StackPanel IsItemsHost="True" MinWidth="200"/>
                  </Border>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <Style TargetType="ToolTip">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="HasDropShadow" Value="False"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ToolTip">
                  <Border Margin="8" Padding="9,5" CornerRadius="7"
                          Background="{DynamicResource MenuBg}" BorderBrush="{DynamicResource MenuBorder}" BorderThickness="1">
                    <Border.Effect><DropShadowEffect BlurRadius="12" ShadowDepth="2" Opacity="0.25"/></Border.Effect>
                    <ContentPresenter TextElement.Foreground="{DynamicResource MenuFg}" TextElement.FontSize="11.5"
                                      TextElement.FontFamily="Segoe UI Variable Text, Segoe UI"/>
                  </Border>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <Style TargetType="Separator">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Separator">
                  <Border Height="1" Margin="10,4" Background="{DynamicResource MenuBorder}"/>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <Style TargetType="MenuItem">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI"/>
            <Setter Property="FontSize" Value="12.5"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="MenuItem">
                  <Border x:Name="Bd" CornerRadius="6" Padding="8,5,14,5" Background="Transparent">
                    <StackPanel Orientation="Horizontal">
                      <TextBlock x:Name="Check" Text="&#x2713;" Width="18" FontWeight="SemiBold"
                                 Foreground="{DynamicResource MenuFg}" Visibility="Hidden"/>
                      <ContentPresenter x:Name="Hdr" ContentSource="Header" RecognizesAccessKey="False"
                                        TextElement.Foreground="{DynamicResource MenuFg}"/>
                    </StackPanel>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="Check" Property="Visibility" Value="Visible"/>
                    </Trigger>
                    <Trigger Property="IsHighlighted" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource MenuHover}"/>
                      <Setter TargetName="Hdr" Property="TextElement.Foreground" Value="White"/>
                      <Setter TargetName="Check" Property="Foreground" Value="White"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;

    // ---- Data ------------------------------------------------------------------------

    async Task RefreshAsync()
    {
        if (_fetching) return;
        _fetching = true;
        _refreshTimer.Stop();
        var next = TimeSpan.FromMinutes(Math.Max(1, _settings.RefreshMinutes));
        try
        {
            _last = await UsageClient.FetchAsync();
            ShowStatus(null);
        }
        catch (UsageException ex)
        {
            ShowStatus(ex.Message);
            if (ex.Backoff) next = TimeSpan.FromMinutes(10);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ShowStatus("Offline. Will retry.");
        }
        catch (Exception ex)
        {
            ShowStatus("Error: " + ex.Message);
        }
        finally
        {
            _fetching = false;
            Render(animate: true);
            _refreshTimer.Interval = next;
            _refreshTimer.Start();
        }
    }

    void ShowStatus(string? msg)
    {
        _status.Text = msg ?? "";
        _status.Visibility = msg is null ? Visibility.Collapsed : Visibility.Visible;
    }

    string TooltipText()
    {
        if (_last is null) return "Claude usage: loading…";
        var plan = string.IsNullOrEmpty(_last.Plan) ? "" : $" {char.ToUpper(_last.Plan[0])}{_last.Plan[1..]}";
        var t = DateTimeOffset.Now - _last.FetchedAt;
        var ago = t.TotalMinutes < 1 ? "just now" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes}m ago" : $"{(int)t.TotalHours}h ago";
        return $"Claude{plan} · updated {ago}";
    }

    void Render(bool animate)
    {
        if (_last is null)
        {
            if (_ringHost.Children.Count == 0) BuildRings([new("", 0, null, LimitStyle.FiveHour)]);
            return;
        }

        var limits = _last.Limits;
        var key = string.Join("|", limits.Select(l => l.Label));
        if (key != _ringKey) { BuildRings(limits); _ringKey = key; }

        bool stale = _status.Visibility == Visibility.Visible;
        _ringHost.Opacity = stale ? 0.5 : 1;
        _legend.Opacity = stale ? 0.5 : 1;

        foreach (var l in limits)
        {
            var ring = _rings[l.Label];
            ring.Color = UsageClient.ColorFor(l.Style, l.Percent);
            ring.LightTheme = _light;
            if (animate) ring.AnimateTo(l.Percent);
            else ring.InvalidateVisual();
        }

        _legend.Children.Clear();
        for (int i = 0; i < limits.Count; i++)
            _legend.Children.Add(LegendRow(limits[i], last: i == limits.Count - 1));
        if (limits.Count == 0)
            _legend.Children.Add(new TextBlock { Text = "No limits", Foreground = Secondary, FontSize = 11 });
    }

    void BuildRings(List<LimitInfo> limits)
    {
        _ringHost.Children.Clear();
        _rings.Clear();
        int n = Math.Max(1, limits.Count);
        double outer = _ringHost.Width / 2;
        double gap = 2.5;
        double thickness = Math.Min(7.5, (outer - 9) / n - gap);
        for (int i = 0; i < limits.Count; i++)
        {
            var ring = new Ring
            {
                Thickness = thickness,
                Radius = outer - thickness / 2 - i * (thickness + gap),
                Color = UsageClient.ColorFor(limits[i].Style, 0),
                LightTheme = _light,
            };
            _rings[limits[i].Label] = ring;
            _ringHost.Children.Add(ring);
        }
        if (limits.Count <= 3) _ringHost.Children.Add(_logo);
    }

    UIElement LegendRow(LimitInfo l, bool last)
    {
        var color = UsageClient.ColorFor(l.Style, l.Percent);

        var label = new TextBlock
        {
            Text = ShortLabel(l.Label),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(color),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var pct = new TextBlock
        {
            Text = $"{Math.Round(l.Percent)}%",
            FontFamily = Display,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Primary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var top = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(pct, Dock.Right);
        top.Children.Add(label);
        top.Children.Add(pct);

        var row = new StackPanel { Margin = new Thickness(0, 0, 0, last ? 0 : 5) };
        row.Children.Add(top);
        var reset = ResetText(l.ResetsAt);
        if (reset.Length > 0)
            row.Children.Add(new TextBlock { Text = reset, FontSize = 10, Foreground = Secondary, Margin = new Thickness(0, -2, 0, 0) });
        return row;
    }

    static string ShortLabel(string label) => label switch { "5-Hour" => "Session", "7-Day" => "Weekly", _ => label };

    static string ResetText(DateTimeOffset? reset)
    {
        if (reset is null) return "";
        var left = reset.Value - DateTimeOffset.Now;
        if (left <= TimeSpan.Zero) return "resetting…";
        if (left.TotalHours < 24)
            return left.TotalHours >= 1 ? $"{(int)left.TotalHours}h {left.Minutes}m" : $"{Math.Max(1, left.Minutes)}m";
        var local = reset.Value.ToLocalTime();
        return local.ToString("ddd ") + local.ToString("t");
    }

    /// <summary>Default to the top-right corner on first run, and always keep the whole card on screen.</summary>
    void EnsureOnScreen()
    {
        if (ActualWidth <= 0) return;
        var area = SystemParameters.WorkArea;
        if (_settings.Left is null || _settings.Top is null)
        {
            Left = area.Right - ActualWidth - 12;
            Top = area.Top + 12;
        }
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        Left = Math.Max(vl - ShadowMargin, Math.Min(Left, vr - ActualWidth + ShadowMargin));
        Top = Math.Max(vt - ShadowMargin, Math.Min(Top, vb - ActualHeight + ShadowMargin));
    }

    // ---- Native: desktop pinning -----------------------------------------------------

    const int GWL_EXSTYLE = -20, GWLP_HWNDPARENT = -8;
    const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
    const int WM_WINDOWPOSCHANGING = 0x46, WM_ACTIVATE = 0x6;
    const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_BOTTOM = new(1);

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [DllImport("user32.dll")] static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    IntPtr _hwnd;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        var ex = (long)GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr((ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW));

        if (!TestMode)
        {
            var progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero) SetWindowLongPtr(_hwnd, GWLP_HWNDPARENT, progman);
        }

        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        SendToBottom();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (TestMode) return IntPtr.Zero;
        if (msg == WM_WINDOWPOSCHANGING)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((pos.flags & SWP_NOZORDER) == 0)
            {
                pos.hwndInsertAfter = HWND_BOTTOM;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        else if (msg == WM_ACTIVATE)
        {
            Dispatcher.BeginInvoke(SendToBottom, DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }

    void SendToBottom()
    {
        if (_hwnd == IntPtr.Zero || TestMode) return;
        SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }
}
