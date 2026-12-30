using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

public partial class LightPanel
{
    internal sealed record StyleChoice(int Id, int Speed);

    // Raised while the strip is connected, unless it was turned off here. After connecting, the app cannot tell
    // whether the strip is lit, so it still sends the choice. Otherwise the choice waits for the power command.
    internal event Action<StyleChoice> StyleSelected;
    internal event Action<byte> StyleSpeedChanged;
    internal bool IsOn => powerState == true;
    internal StyleChoice ActiveStyle => activeStyle == null ? null : new(activeStyle.Id, (int)StyleSpeed.Value);

    static readonly string stylePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Luz do monitor", "estilo.json");
    StripStyle activeStyle;
    StyleChoice savedStyle;
    bool showingStyle;
    double stylePhase;
    readonly SolidColorBrush[] leds = new SolidColorBrush[40];
    readonly System.Diagnostics.Stopwatch styleClock = new();
    readonly DispatcherTimer styleTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
    readonly DispatcherTimer speedDebounce = new() { Interval = TimeSpan.FromMilliseconds(90) };

    bool linked;
    bool StylesReachStrip => linked && powerState != false;
    bool PreviewingStyle => activeStyle != null && StyleSection.IsExpanded;
    // Connecting sends the current style or color, so the drawing shows it even before the first power command.
    bool LightShown => powerState == true || PreviewingStyle || StylesReachStrip && (activeStyle != null || HasAdjustments);

    void InitializeStyles()
    {
        DrawLeds();
        styleTimer.Tick += (s,e) => {
            stylePhase += styleClock.Elapsed.TotalSeconds * StripStyles.Rate(StyleSpeed.Value);
            styleClock.Restart();
            PaintLeds();
        };
        StyleGroups.ItemsSource = StripStyles.Groups;
        StyleGroups.SelectionChanged += (s,e) => {
            bool outer = showingStyle;
            showingStyle = true;
            StyleList.ItemsSource = StripStyles.All.Where(style => style.Group == (string)StyleGroups.SelectedItem).ToList();
            StyleList.SelectedItem = activeStyle;
            showingStyle = outer;
            if (StyleList.Items.Count > 0) StyleList.ScrollIntoView(StyleList.SelectedItem ?? StyleList.Items[0]);
        };
        StyleList.SelectionChanged += (s,e) => {
            if (showingStyle || StyleList.SelectedItem is not StripStyle style) return;
            SetActiveStyle(style);
            if (StylesReachStrip) StyleSelected?.Invoke(ActiveStyle);
        };
        StyleSpeed.ValueChanged += (s,e) => {
            UpdateStyleControls();
            speedDebounce.Stop();
            if (!showingStyle) speedDebounce.Start();
        };
        speedDebounce.Tick += (s,e) => {
            speedDebounce.Stop();
            if (StylesReachStrip && activeStyle != null) StyleSpeedChanged?.Invoke((byte)StyleSpeed.Value);
        };
        try {
            var saved = JsonSerializer.Deserialize<StyleChoice>(File.ReadAllText(stylePath));
            if (saved is { Speed: >= 0 and <= 100 } && StripStyles.Find(saved.Id) != null) savedStyle = saved;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            // No style saved for this Windows user.
        }
        RestoreSavedStyle();
    }

    // Makes the style saved by this Windows user the active one, or none if there is no saved style.
    internal StyleChoice RestoreSavedStyle()
    {
        UseStyle(savedStyle);
        return savedStyle;
    }

    // Selects a style without sending or saving it. Null goes back to the color.
    internal void UseStyle(StyleChoice choice)
    {
        showingStyle = true;
        if (choice != null) StyleSpeed.Value = choice.Speed;
        var style = choice == null ? null : StripStyles.Find(choice.Id);
        StyleGroups.SelectedItem = style?.Group ?? StyleGroups.SelectedItem ?? StripStyles.Groups[0];
        StyleList.SelectedItem = style;
        showingStyle = false;
        SetActiveStyle(style);
    }

    void ClearStyle()
    {
        if (activeStyle == null) return;
        showingStyle = true;
        StyleList.SelectedItem = null;
        showingStyle = false;
        SetActiveStyle(null);
    }

    void SetActiveStyle(StripStyle style)
    {
        activeStyle = style;
        stylePhase = 0;
        UpdateStyleControls();
        AnimateBacklight(powerState == true);
    }

    void UpdateStyleControls()
    {
        StyleSpeedPercent.Text = (int)StyleSpeed.Value + "%";
        bool saved = activeStyle != null && ActiveStyle == savedStyle;
        SaveStyle.IsEnabled = activeStyle != null;
        SaveStyle.Opacity = activeStyle != null ? 1 : .45;
        SaveStyle.Content = saved ? "Remover estilo salvo" : "☆  Salvar estilo";
        SaveStyle.Background = new SolidColorBrush(saved ? Color.FromRgb(43,50,64) : Color.FromRgb(163,235,218));
        SaveStyle.Foreground = new SolidColorBrush(saved ? Color.FromRgb(218,230,242) : Color.FromRgb(21,51,44));
        SaveStyle.ToolTip = saved ? "Remover o estilo salvo deste usuário do Windows" : "Salvar o estilo para este usuário do Windows";
        System.Windows.Automation.AutomationProperties.SetName(SaveStyle, (string)SaveStyle.ToolTip);
        StyleHint.Text = activeStyle == null ? "Escolha um estilo para ver no monitor acima."
            : !StylesReachStrip ? "Só no desenho. Clique em Ligar para tocar na fita."
            : activeStyle.Motion == Motion.Auto ? "A fita segue a própria sequência. O desenho é só ilustrativo."
            : powerState == true ? "Tocando na fita." : "Enviado à fita. Se ela estiver apagada, clique em Ligar.";
    }

    void ToggleSavedStyle(object sender, RoutedEventArgs e)
    {
        var updated = ActiveStyle == savedStyle ? null : ActiveStyle;
        try {
            if (updated == null) File.Delete(stylePath);
            else {
                Directory.CreateDirectory(Path.GetDirectoryName(stylePath));
                File.WriteAllText(stylePath + ".tmp", JsonSerializer.Serialize(updated));
                File.Move(stylePath + ".tmp", stylePath, true);
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            StyleHint.Text = "Não foi possível salvar o estilo neste perfil.";
            return;
        }
        savedStyle = updated;
        UpdateStyleControls();
    }

    // One short stroke per LED, following the same outline as the original light.
    void DrawLeds()
    {
        var outline = PathGeometry.CreateFromGeometry(LightCore.Data);
        Point At(int index) { outline.GetPointAtFractionLength((double)index / leds.Length, out var point, out _); return point; }
        for (int i = 0; i < leds.Length; i++) {
            leds[i] = new SolidColorBrush(Colors.Transparent);
            Point from = At(i), to = At(i + 1);
            foreach (var (layer, thickness) in new[] { (StyleGlow, 18d), (StyleCore, 11d) })
                layer.Children.Add(new Line { X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y, Stroke = leds[i], StrokeThickness = thickness });
        }
    }

    void PaintLeds()
    {
        if (activeStyle == null) {
            foreach (var led in leds) led.Color = Color.FromRgb(selected.R, selected.G, selected.B);
            return;
        }
        for (int i = 0; i < leds.Length; i++) {
            var (r, g, b) = StripStyles.Sample(activeStyle, (i + .5) / leds.Length, stylePhase);
            double level = Math.Max(r, Math.Max(g, b));
            byte Channel(double value) => level > 0 ? (byte)(255 * value / level) : (byte)0;
            leds[i].Color = Color.FromArgb((byte)(255 * level), Channel(r), Channel(g), Channel(b));
        }
    }

    void ShowColorLight()
    {
        if (activeStyle == null && ShowStyleLight(false)) StopRainbow();
    }

    // Draws the active style or the chosen color. Returns false when neither exists, to keep the original light.
    bool ShowStyleLight(bool animate)
    {
        bool style = activeStyle != null || HasAdjustments;
        RainbowLight.Visibility = style ? Visibility.Collapsed : Visibility.Visible;
        StyleLight.Visibility = style ? Visibility.Visible : Visibility.Collapsed;
        if (activeStyle == null || !animate) {
            styleTimer.Stop();
            // A still frame part of the way in shows the colors when Windows animations are off.
            if (style) { stylePhase = 1.6; PaintLeds(); }
        } else if (!styleTimer.IsEnabled) {
            PaintLeds();
            styleClock.Restart();
            styleTimer.Start();
        }
        return style;
    }
}
