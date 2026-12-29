using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Forms = System.Windows.Forms;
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
        Highlight.Background = segmentColor;
        OnSegment.SizeChanged += (s,e) => MoveHighlight(false);
        Percent.Text = "100%";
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
            Percent.Text = ((int)e.NewValue) + "%";
            Preview();
            debounce.Stop();
            debounce.Start();
        };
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
    void SelectColor(Drawing.Color color) { selected = color; Preview(); ColorSelected?.Invoke(color); }
    void Choose(object s, RoutedEventArgs e)
    {
        using var dialog = new Forms.ColorDialog { FullOpen = true, Color = selected };
        var handle = new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(this)).Handle;
        var owner = new Forms.NativeWindow();
        owner.AssignHandle(handle);
        try {
            if (dialog.ShowDialog(owner) == Forms.DialogResult.OK) SelectColor(dialog.Color);
        } finally { owner.ReleaseHandle(); }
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
