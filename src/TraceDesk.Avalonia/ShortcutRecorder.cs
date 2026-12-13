using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace TraceDesk.Avalonia;

internal sealed class ShortcutRecorder : Button
{
    private bool recording;
    internal string Gesture { get; private set; } = "";
    internal event Action? GestureChanged;
    protected override Type StyleKeyOverride => typeof(Button);

    internal ShortcutRecorder(string label, string gesture)
    {
        Classes.Add("tool");
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(this, label);
        SetGesture(gesture);
        Click += (_, _) =>
        {
            Focus();
            recording = true;
            Content = "Нажмите сочетание…";
        };
        LostFocus += (_, _) => SetGesture(Gesture);
        AddHandler(KeyDownEvent, Record, RoutingStrategies.Tunnel);
    }

    internal void SetGesture(string value)
    {
        recording = false;
        bool changed = Gesture != value;
        Gesture = value;
        Content = value.Length == 0 ? "Не назначено" : value.Replace("OemComma", ",");
        if (changed) GestureChanged?.Invoke();
    }

    private void Record(object? sender, KeyEventArgs e)
    {
        if (!recording || e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift) return;
        e.Handled = true;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) SetGesture(Gesture);
        else if (e.Key is not (Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
                 or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin))
            SetGesture(new KeyGesture(e.Key, e.KeyModifiers).ToString());
    }
}
