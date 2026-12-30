using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

public partial class ClockField : UserControl
{
    int value;
    int firstDigit = -1;
    long lastKey;
    public int Maximum { get; set; } = 59;
    public int Value {
        get => value;
        set {
            this.value = Math.Clamp(value, 0, Maximum);
            Digits.Text = this.value.ToString("00");
            AutomationProperties.SetItemStatus(this, Digits.Text);
        }
    }

    public ClockField()
    {
        InitializeComponent();
        Loaded += (s,e) => {
            var label = AutomationProperties.GetName(this);
            AutomationProperties.SetName(Increase, "Aumentar " + label);
            AutomationProperties.SetName(Decrease, "Diminuir " + label);
        };
    }

    void Step(int delta)
    {
        firstDigit = -1;
        Value = (Value + delta + Maximum + 1) % (Maximum + 1);
    }
    void StepUp(object s, RoutedEventArgs e) { Focus(); Step(1); }
    void StepDown(object s, RoutedEventArgs e) { Focus(); Step(-1); }
    void FocusDigits(object s, MouseButtonEventArgs e) => Focus();
    void ResetEntry(object s, KeyboardFocusChangedEventArgs e) => firstDigit = -1;
    void KeyPressed(object s, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Up) Step(1);
        else if (e.Key == Key.Down) Step(-1);
        else {
            int digit = e.Key >= Key.NumPad0 && e.Key <= Key.NumPad9 ? e.Key - Key.NumPad0 : e.Key - Key.D0;
            if (digit < 0 || digit > 9) return;
            int combined = firstDigit * 10 + digit;
            bool pair = firstDigit >= 0 && Environment.TickCount64 - lastKey < 1500 && combined <= Maximum;
            Value = pair ? combined : digit;
            firstDigit = pair ? -1 : digit;
            lastKey = Environment.TickCount64;
        }
        e.Handled = true;
    }
}
