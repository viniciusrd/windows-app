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
    public enum Link { Offline, Connecting, Online }
    public void ShowConnection(Link state)
    {
        if (state != Link.Online) ShowPower(null);
        ConnectionLabel.Text = state switch { Link.Online => "Conectada", Link.Connecting => "Conectando…", _ => "Desconectada" };
        Indicator.Fill = state switch { Link.Online => Brushes.Aquamarine, Link.Connecting => Brushes.Gold, _ => Brushes.LightSlateGray };
        Retry.Visibility = state == Link.Offline ? Visibility.Visible : Visibility.Collapsed;
    }
    void RetryConnection(object sender, RoutedEventArgs e) => Reconnect?.Invoke();
    Drawing.Color selected = Drawing.Color.White;
    readonly System.Windows.Threading.DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(90) };

    public LightPanel()
    {
        InitializeComponent();
        LoadFavorites();
        Editor.IsEnabled = false;
        Highlight.Background = segmentColor;
        OnSegment.SizeChanged += (s,e) => MoveHighlight(false);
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

    void MoveHighlight(bool animate)
    {
        double position = powerState == false ? OnSegment.ActualWidth : 0;
        double current = Slide.X;
        Slide.BeginAnimation(TranslateTransform.XProperty, null);
        Slide.X = position;
        if (animate)
            Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(current, position, TimeSpan.FromMilliseconds(220)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            });
    }
    public void ShowPower(bool? enabled)
    {
        if (powerState == enabled) return;
        bool transition = powerState.HasValue && enabled.HasValue && IsVisible && SystemParameters.ClientAreaAnimation;
        powerState = enabled;
        MoveHighlight(transition);
        Highlight.Opacity = enabled.HasValue ? 1 : 0;
        Color current = segmentColor.Color;
        Color target = ((SolidColorBrush)(enabled == true ? OnSegment.BorderBrush : OffSegment.BorderBrush)).Color;
        segmentColor.BeginAnimation(SolidColorBrush.ColorProperty, null);
        segmentColor.Color = target;
        if (transition)
            segmentColor.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(current, target, TimeSpan.FromMilliseconds(220)) { FillBehavior = FillBehavior.Stop });
        OnSegment.Tag = enabled == true ? "active" : null;
        OffSegment.Tag = enabled == false ? "active" : null;
        System.Windows.Automation.AutomationProperties.SetItemStatus(OnSegment, enabled == true ? "Selecionado" : "");
        System.Windows.Automation.AutomationProperties.SetItemStatus(OffSegment, enabled == false ? "Selecionado" : "");
        Preview();
    }

    void Preview()
    {
        double level = Intensity.Value / 100;
        Glow.Color = Color.FromRgb(selected.R, selected.G, selected.B);
        Halo.Opacity = powerState == true ? level : 0;
    }
    const int Diameter = 184;
    const double Radius = Diameter / 2.0;
    bool expanded;
    double hue, saturation;
    public event Action<double, bool> ResizeEditor;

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
        FavoriteToggle.Content = saved ? "★  Salva" : "☆  Salvar cor";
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
        if (color.ToArgb() == selected.ToArgb() && Wheel.IsMouseCaptured) return;
        selected = color;
        UpdateFavoriteToggle();
        Sample.Background = new SolidColorBrush(Color.FromRgb(color.R,color.G,color.B));
        Rgb.Text = $"RGB  {color.R} · {color.G} · {color.B}";
        Preview();
        if (!loadingAdjustments) ScheduleSave();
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
        ResizeEditor?.Invoke(height, expanded);
        Editor.IsEnabled = expanded;
        Customize.Content = expanded ? "Recolher" : "Personalizar…";
        Transition(Editor, HeightProperty, height);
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
