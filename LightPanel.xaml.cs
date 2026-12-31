using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

public partial class LightPanel : UserControl
{
    public event Action<bool> Power;
    public event Action<Drawing.Color> ColorSelected;
    public event Action<byte> Brightness;
    public event Action CloseRequested;
    public event Action MinimizeRequested;
    public event Action DragRequested;
    public event Action Reconnect;
    public event Action Disconnect;
    Link connectionState;
    public enum Link { Offline, Connecting, Online }
    public void ShowConnection(Link state)
    {
        linked = state == Link.Online;
        if (!linked) ShowPower(null);
        UpdateStyleControls();
        AnimateBacklight(powerState == true);
        ConnectionLabel.Text = state switch { Link.Online => "Conectada", Link.Connecting => "Conectando…", _ => "Desconectada" };
        bool connecting = state == Link.Connecting;
        Indicator.Visibility = connecting ? Visibility.Collapsed : Visibility.Visible;
        Indicator.Fill = state == Link.Online ? Brushes.Aquamarine : Brushes.LightCoral;
        ConnectionSpinner.Visibility = connecting ? Visibility.Visible : Visibility.Collapsed;
        connectionState = state;
        Retry.Visibility = connecting ? Visibility.Hidden : Visibility.Visible;
        Retry.Content = state == Link.Online ? "Desconectar" : "Conectar";
        Retry.Background = state == Link.Online ? new SolidColorBrush(Color.FromRgb(43,50,64)) : Brushes.SeaGreen;
        Retry.Foreground = state == Link.Online ? new SolidColorBrush(Color.FromRgb(218,230,242)) : Foreground;
        Retry.ToolTip = state == Link.Online ? "Desconectar a fita LED" : "Conectar a fita LED";
        UpdateLedSummary();
    }
    void UpdateLedSummary() => LedSummary.Text = connectionState switch {
        Link.Connecting => "Conectando…",
        Link.Offline => "Desconectada",
        _ => powerState switch { true => "Conectada · Ligada", false => "Conectada · Desligada", _ => "Conectada" }
    };

    enum Page { Home, Led, Monitor, Air }
    void OpenPage(object sender, RoutedEventArgs e) => ShowPage(Enum.Parse<Page>((string)((Button)sender).Tag));
    void GoHome(object sender, RoutedEventArgs e) => ShowPage(Page.Home);

    // Pages only change what is visible. The strip connection, schedule and style keep running behind them.
    void ShowPage(Page page)
    {
        var previous = PageTitle.Tag is Page shown ? shown : Page.Home;
        PageTitle.Tag = page;
        PageTitle.Text = page switch { Page.Led => "LED", Page.Monitor => "Monitor", Page.Air => "Ar", _ => "Painel Setup Gamer" };
        static Visibility When(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = When(page != Page.Home);
        HomePage.Visibility = When(page == Page.Home);
        LinkRow.Visibility = LedPage.Visibility = StripPower.Visibility = When(page == Page.Led);
        MonitorPage.Visibility = ScreenInfo.Visibility = When(page == Page.Monitor);
        DrawingCard.Visibility = When(page is Page.Led or Page.Monitor);
        AirPage.Visibility = When(page == Page.Air);
        if (page == Page.Monitor && displayWindow != IntPtr.Zero) RefreshDisplay(displayWindow);
        // Keyboard users stay in place when the button they pressed disappears.
        if (page != Page.Home) BackButton.Focus();
        else (previous switch { Page.Monitor => MonitorCard, Page.Air => AirCard, _ => LedCard }).Focus();
    }
    void RetryConnection(object sender, RoutedEventArgs e)
    {
        if (connectionState == Link.Online) Disconnect?.Invoke();
        else if (connectionState == Link.Offline) Reconnect?.Invoke();
    }
    Drawing.Color selected = Drawing.Color.White;
    readonly System.Windows.Threading.DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(90) };

    public LightPanel()
    {
        InitializeComponent();
        ConnectionSpinner.IsVisibleChanged += (s,e) => {
            var rotation = ConnectionSpinner.IsVisible && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(850)) { RepeatBehavior = RepeatBehavior.Forever }
                : null;
            SpinnerRotation.BeginAnimation(RotateTransform.AngleProperty,rotation);
        };
        DisplaySlider.ValueChanged += DisplayChanged;
        IsVisibleChanged += (s,e) => AnimateBacklight(powerState == true);
        LoadFavorites();
        Editor.IsEnabled = false;
        Highlight.Background = segmentColor;
        HdrHighlight.Background = hdrColor;
        HdrOn.SizeChanged += (s,e) => MoveHighlight(HdrSlide,HdrOn,hdrState,false);
        OnSegment.SizeChanged += (s,e) => MoveHighlight(Slide,OnSegment,powerState,false);
        LoadAdjustments();
        Percent.Text = ((int)Intensity.Value) + "%";
        foreach (var (name, color) in new[] {
            ("Vermelho", Drawing.Color.Red), ("Laranja", Drawing.Color.Orange), ("Amarelo", Drawing.Color.Gold),
            ("Verde", Drawing.Color.Lime), ("Ciano", Drawing.Color.Cyan), ("Azul", Drawing.Color.Blue),
            ("Magenta", Drawing.Color.Magenta), ("Branco", Drawing.Color.White) }) {
            var button = new Button { Background = new SolidColorBrush(Color.FromRgb(color.R,color.G,color.B)),
                ToolTip = name, Height = 28, Margin = new Thickness(2,0,2,0) };
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            button.Click += (s,e) => SelectColor(color);
            Swatches.Children.Add(button);
        }
        debounce.Tick += (s,e) => { debounce.Stop(); Brightness?.Invoke((byte)Intensity.Value); };
        Intensity.ValueChanged += (s,e) => {
            ScheduleSave();
            Percent.Text = ((int)e.NewValue) + "%";
            Preview();
            debounce.Stop();
            debounce.Start();
        };
        InitializeStyles();
        // HDR can also change outside the panel, for example with Win+Alt+B.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s,e) => Dispatcher.BeginInvoke(new Action(() => {
            if (hdrDevice != null && HdrOn.IsEnabled) _ = ReadHdr(hdrDevice);
        }));
    }
    internal Drawing.Color CurrentColor => selected;
    internal byte CurrentBrightness => (byte)Intensity.Value;
    internal bool HasAdjustments { get; private set; }
    bool loadingAdjustments, dirty;
    readonly System.Windows.Threading.DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    static readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Luz do monitor", "ajustes.json");
    sealed record Adjustments(int? Rgb, int? Brightness);

    void LoadAdjustments()
    {
        saveTimer.Tick += (s,e) => FlushAdjustments();
        loadingAdjustments = true;
        try {
            var settings = JsonSerializer.Deserialize<Adjustments>(File.ReadAllText(settingsPath));
            if (settings?.Rgb is not int rgb || rgb is < 0 or > 0xffffff ||
                settings.Brightness is not int brightness || brightness is < 0 or > 100) return;
            Intensity.Value = brightness;
            SelectColor(Drawing.Color.FromArgb(255, rgb >> 16, rgb >> 8 & 255, rgb & 255));
            HasAdjustments = true;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            // First run or unavailable profile. Keep the panel defaults.
        } finally { loadingAdjustments = false; }
    }

    void ScheduleSave()
    {
        dirty = HasAdjustments = true;
        saveTimer.Stop();
        saveTimer.Start();
    }

    internal void FlushAdjustments()
    {
        saveTimer.Stop();
        if (!dirty) return;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            File.WriteAllText(settingsPath + ".tmp", JsonSerializer.Serialize(new Adjustments(selected.ToArgb() & 0xffffff, CurrentBrightness)));
            File.Move(settingsPath + ".tmp", settingsPath, true);
            dirty = false;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Intensity.ToolTip = "Não foi possível salvar os ajustes neste perfil.";
        }
    }

    readonly SolidColorBrush segmentColor = new(Colors.Transparent);
    bool? powerState;

    static void MoveHighlight(TranslateTransform slide, Button on, bool? state, bool animate)
    {
        double position = state == false ? on.ActualWidth : 0;
        double current = slide.X;
        slide.BeginAnimation(TranslateTransform.XProperty, null);
        slide.X = position;
        if (animate)
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(current, position, TimeSpan.FromMilliseconds(220)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            });
    }
    public void ShowPower(bool? enabled)
    {
        if (powerState == enabled) {
            if (enabled == true) AnimateBacklight(true);
            return;
        }
        SetSegment(ref powerState,enabled,OnSegment,OffSegment,Highlight,Slide,segmentColor);
        Preview();
        UpdateStyleControls();
        UpdateLedSummary();
        AnimateBacklight(enabled == true);
    }

    bool? hdrState;
    readonly SolidColorBrush hdrColor = new(Colors.Transparent);
    void SetSegment(ref bool? previous, bool? enabled, Button on, Button off, Border highlight, TranslateTransform slide, SolidColorBrush brush)
    {
        bool transition = previous.HasValue && enabled.HasValue && IsVisible && SystemParameters.ClientAreaAnimation;
        previous = enabled;
        MoveHighlight(slide,on,enabled,transition);
        highlight.Opacity = enabled.HasValue ? 1 : 0;
        Color current = brush.Color;
        Color target = ((SolidColorBrush)(enabled == true ? on.BorderBrush : off.BorderBrush)).Color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        brush.Color = target;
        if (transition)
            brush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(current, target, TimeSpan.FromMilliseconds(220)) { FillBehavior = FillBehavior.Stop });
        on.Tag = enabled == true ? "active" : null;
        off.Tag = enabled == false ? "active" : null;
        System.Windows.Automation.AutomationProperties.SetItemStatus(on, enabled == true ? "Selecionado" : "");
        System.Windows.Automation.AutomationProperties.SetItemStatus(off, enabled == false ? "Selecionado" : "");
    }
    void AnimateBacklight(bool on)
    {
        on |= LightShown;
        bool animate = IsVisible && SystemParameters.ClientAreaAnimation;
        double current = Halo.Opacity;
        Halo.BeginAnimation(OpacityProperty, null);
        Halo.Opacity = on ? 1 : 0;
        // While fading out, the style keeps moving until the fade ends.
        bool style = ShowStyleLight(animate && (on || current > 0));
        if (style) StopRainbow();
        if (on && animate && !style && !Flow.HasAnimatedProperties) {
            Flow.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -104, TimeSpan.FromSeconds(4.8)) {
                RepeatBehavior = RepeatBehavior.Forever
            });
            Backlight.BeginAnimation(OpacityProperty, new DoubleAnimation(.74, 1, TimeSpan.FromSeconds(1.6)) {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
        }
        if (!animate) { StopWave(); return; }
        var fade = new DoubleAnimation(current, Halo.Opacity, TimeSpan.FromMilliseconds(on ? 520 : 720)) {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop
        };
        if (!on) fade.Completed += (s,e) => { if (!LightShown) StopWave(); };
        Halo.BeginAnimation(OpacityProperty, fade);
    }

    void StopWave()
    {
        styleTimer.Stop();
        StopRainbow();
    }

    void StopRainbow()
    {
        Flow.BeginAnimation(TranslateTransform.XProperty, null);
        Backlight.BeginAnimation(OpacityProperty, null);
    }

    void Preview() => Wave.Opacity = Intensity.Value / 100;
    const int Diameter = 184;
    const double Radius = Diameter / 2.0;
    bool expanded;
    double hue, saturation;


    static Drawing.Color Mix(double angle, double saturation)
    {
        double sector = ((angle / (Math.PI / 3)) % 6 + 6) % 6;
        double rising = sector - Math.Floor(sector);
        int low = (int)Math.Round(255 * (1 - saturation));
        int up = (int)Math.Round(low + (255 - low) * rising);
        int down = 255 + low - up;
        return (int)sector switch {
            0 => Drawing.Color.FromArgb(255, up, low), 1 => Drawing.Color.FromArgb(down, 255, low),
            2 => Drawing.Color.FromArgb(low, 255, up), 3 => Drawing.Color.FromArgb(low, down, 255),
            4 => Drawing.Color.FromArgb(up, low, 255), _ => Drawing.Color.FromArgb(255, low, down)
        };
    }

    static BitmapSource MakeWheel()
    {
        const int size = Diameter * 2;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++) {
                double dx = x + .5 - size / 2, dy = y + .5 - size / 2;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance > size / 2) continue;
                var c = Mix(Math.Atan2(dy, dx), distance / (size / 2));
                int offset = (y * size + x) * 4;
                pixels[offset] = c.B; pixels[offset + 1] = c.G; pixels[offset + 2] = c.R;
                pixels[offset + 3] = (byte)(255 * Math.Clamp(size / 2 - distance, 0, 1));
            }
        var image = BitmapSource.Create(size,size,192,192,PixelFormats.Bgra32,null,pixels,size*4);
        image.Freeze();
        return image;
    }

    readonly List<int> favorites = new();
    static readonly string favoritesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Luz do monitor", "favoritas.json");

    void LoadFavorites()
    {
        try {
            var entries = JsonSerializer.Deserialize<List<int>>(File.ReadAllText(favoritesPath));
            if (entries != null) favorites.AddRange(entries.Where(rgb => rgb >= 0 && rgb <= 0xffffff).Distinct());
        } catch (FileNotFoundException) {
        } catch (DirectoryNotFoundException) {
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Favorites.ToolTip = "Não foi possível carregar as favoritas.";
        }
        RenderFavorites();
    }

    void UpdateFavoriteToggle()
    {
        bool saved = favorites.Contains(selected.ToArgb() & 0xffffff);
        FavoriteToggle.Content = saved ? "Remover cor" : "☆  Salvar cor";
        FavoriteToggle.ToolTip = saved ? "Remover esta cor das favoritas" : "Salvar a cor selecionada";
        System.Windows.Automation.AutomationProperties.SetName(FavoriteToggle, (string)FavoriteToggle.ToolTip);
    }

    void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        int rgb = selected.ToArgb() & 0xffffff;
        var updated = new List<int>(favorites);
        if (!updated.Remove(rgb)) updated.Add(rgb);
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(favoritesPath));
            File.WriteAllText(favoritesPath + ".tmp", JsonSerializer.Serialize(updated));
            File.Move(favoritesPath + ".tmp", favoritesPath, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            FavoriteToggle.ToolTip = "Não foi possível salvar as favoritas neste perfil.";
            return;
        }
        favorites.Clear();
        favorites.AddRange(updated);
        RenderFavorites();
    }

    void RenderFavorites()
    {
        Favorites.Children.Clear();
        foreach (int rgb in favorites) {
            var color = Drawing.Color.FromArgb(255, rgb >> 16, (rgb >> 8) & 255, rgb & 255);
            string label = $"Favorita #{rgb:X6}";
            var button = new Button { Background = new SolidColorBrush(Color.FromRgb(color.R,color.G,color.B)),
                Width = 32, Height = 26, Margin = new Thickness(2,7,2,0), ToolTip = label };
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            button.Click += (s,e) => SelectColor(color);
            Favorites.Children.Add(button);
        }
        UpdateFavoriteToggle();
    }

    void SelectColor(Drawing.Color color)
    {
        hue = color.GetHue() * Math.PI / 180;
        int max = Math.Max(color.R, Math.Max(color.G, color.B));
        saturation = max == 0 ? 0 : 1 - Math.Min(color.R, Math.Min(color.G, color.B)) / (double)max;
        ApplyColor(color);
    }

    void ApplyColor(Drawing.Color color)
    {
        Canvas.SetLeft(Marker, Radius + Math.Cos(hue)*Radius*saturation - Marker.Width/2);
        Canvas.SetTop(Marker, Radius + Math.Sin(hue)*Radius*saturation - Marker.Height/2);
        if (HasAdjustments && color.ToArgb() == selected.ToArgb() && Wheel.IsMouseCaptured) return;
        selected = color;
        UpdateFavoriteToggle();
        Sample.Background = new SolidColorBrush(Color.FromRgb(color.R,color.G,color.B));
        Rgb.Text = $"RGB  {color.R} · {color.G} · {color.B}";
        Preview();
        if (!loadingAdjustments) { ScheduleSave(); ClearStyle(); ShowColorLight(); }
        ColorSelected?.Invoke(color);
    }

    void Pick(Point point)
    {
        double x = point.X - Radius, y = point.Y - Radius;
        hue = Math.Atan2(y, x);
        saturation = Math.Min(1, Math.Sqrt(x*x + y*y) / Radius);
        ApplyColor(Mix(hue,saturation));
    }

    void WheelDown(object s, MouseButtonEventArgs e)
    {
        Wheel.Focus();
        Wheel.CaptureMouse();
        Pick(e.GetPosition(Wheel));
    }
    void WheelMove(object s, MouseEventArgs e) { if (Wheel.IsMouseCaptured) Pick(e.GetPosition(Wheel)); }
    void WheelUp(object s, MouseButtonEventArgs e) { if (Wheel.IsMouseCaptured) Wheel.ReleaseMouseCapture(); }
    void WheelKey(object s, KeyEventArgs e)
    {
        switch (e.Key) {
            case Key.Left: hue -= Math.PI/90; break;
            case Key.Right: hue += Math.PI/90; break;
            case Key.Up: saturation = Math.Min(1,saturation+.02); break;
            case Key.Down: saturation = Math.Max(0,saturation-.02); break;
            default: return;
        }
        ApplyColor(Mix(hue,saturation));
        e.Handled = true;
    }

    internal static void Transition(DependencyObject target, DependencyProperty property, double end)
    {
        var element = (UIElement)target;
        double start = (double)element.GetValue(property);
        element.BeginAnimation(property,null);
        element.SetValue(property,end);
        if (SystemParameters.ClientAreaAnimation && start != end)
            element.BeginAnimation(property,new DoubleAnimation(start,end,TimeSpan.FromMilliseconds(230)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }

    void Choose(object s, RoutedEventArgs e)
    {
        expanded = !expanded;
        Spectrum.Source ??= MakeWheel();
        double height = expanded ? 226 : 0;

        Editor.IsEnabled = expanded;
        Customize.Content = expanded ? "Recolher" : "Personalizar…";
        Transition(Editor, HeightProperty, height);
    }

    void RgbLayoutChanged(object sender, RoutedEventArgs e)
    {
        // One section at a time, so the panel does not have to shrink to fit the screen.
        if (sender is Expander { IsExpanded: true } opened)
            foreach (var other in LedPage.Children.OfType<Expander>())
                if (other != opened) other.IsExpanded = false;
        if (sender is Expander section && section.Template.FindName("Reveal",section) is SectionReveal reveal)
            reveal.SetExpanded(section.IsExpanded);
        if (sender == StyleSection) {
            AnimateBacklight(powerState == true);
            if (StyleSection.IsExpanded && StyleList.SelectedItem != null) StyleList.ScrollIntoView(StyleList.SelectedItem);
        }
    }
    IntPtr displayWindow;
    string hdrDevice;
    int hdrRevision;
    async void ChangeHdr(object sender, RoutedEventArgs e) => await ReadHdr(hdrDevice,sender==HdrOn);
    async System.Threading.Tasks.Task ReadHdr(string deviceName,bool? desired=null)
    {
        int revision=++hdrRevision;
        HdrOn.IsEnabled=HdrOff.IsEnabled=false;
        var state=await System.Threading.Tasks.Task.Run(()=>DisplayHdr.Access(deviceName,desired));
        if (revision!=hdrRevision) return;
        HdrOn.IsEnabled=HdrOff.IsEnabled=state.Enabled.HasValue;
        HdrStatus.Text=state.Message;
        MonitorName.Text = state.Monitor;
        SetSegment(ref hdrState,state.Enabled,HdrOn,HdrOff,HdrHighlight,HdrSlide,hdrColor);
        HdrBadge.Visibility = state.Enabled.HasValue ? Visibility.Visible : Visibility.Collapsed;
        bool hdr = state.Enabled == true;
        MonitorSummary.Text = state.Enabled.HasValue ? (hdr ? "HDR ligado" : "HDR desligado") : "Brilho e HDR";
        HdrSwitch.Background = hdr ? HdrOn.BorderBrush : new SolidColorBrush(Color.FromRgb(24,32,42));
        HdrKnob.HorizontalAlignment = hdr ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        HdrKnob.Fill = hdr ? new SolidColorBrush(Color.FromRgb(21,58,51)) : Brushes.White;
    }

    IntPtr display;
    int displayRevision;
    readonly System.Threading.SemaphoreSlim displayGate = new(1,1);
    bool updatingDisplay;
    internal async void RefreshDisplay(IntPtr window)
    {
        displayWindow=window;
        hdrDevice=System.Windows.Forms.Screen.FromHandle(window).DeviceName;
        _ = ReadHdr(hdrDevice);
        display = DisplayBrightness.MonitorFromWindow(window,2);
        int revision = ++displayRevision;
        DisplaySlider.IsEnabled = false;
        DisplayPercent.Text = "…";
        await AccessDisplay(revision,display,null);
    }

    async void DisplayChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingDisplay || !DisplaySlider.IsEnabled) return;
        int revision = ++displayRevision;
        int percent = (int)e.NewValue;
        DisplayPercent.Text = percent + "%";
        await System.Threading.Tasks.Task.Delay(100);
        if (revision == displayRevision) await AccessDisplay(revision,display,percent);
    }

    async System.Threading.Tasks.Task AccessDisplay(int revision, IntPtr monitor, int? requested)
    {
        await displayGate.WaitAsync();
        try {
            if (revision != displayRevision) return;
            int? result = await System.Threading.Tasks.Task.Run(() => DisplayBrightness.Access(monitor,requested));
            if (revision != displayRevision) return;
            updatingDisplay = true;
            DisplayPercent.Text = result.HasValue ? result + "%" : "Indisponível";
            DisplaySlider.IsEnabled = result.HasValue;
            if (result.HasValue) DisplaySlider.Value = result.Value;
            DisplaySlider.ToolTip = result.HasValue ? "Brilho físico da tela" : "Verifique se DDC/CI está ativo no menu do monitor.";
        } finally { updatingDisplay = false; displayGate.Release(); }
    }

    void ClosePanel(object s, RoutedEventArgs e) => CloseRequested?.Invoke();
    void MinimizePanel(object s, RoutedEventArgs e) => MinimizeRequested?.Invoke();
    void GrabTitle(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        DragRequested?.Invoke();
    }
    void PowerOn(object s, RoutedEventArgs e) => Power?.Invoke(true);
    void PowerOff(object s, RoutedEventArgs e) => Power?.Invoke(false);
}
