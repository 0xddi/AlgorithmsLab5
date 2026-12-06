using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using GraphLab.Controls;

namespace GraphLab;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        Classes.Set("motion", MotionSettings.Enabled);
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void ToggleTheme(object? sender, RoutedEventArgs e)
    {
        if (Application.Current is not { } app || sender is not Button button) return;
        bool dark = app.ActualThemeVariant != ThemeVariant.Dark;
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        button.Content = dark ? "Светлая тема" : "Тёмная тема";
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None || e.Handled) return;
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox or NumericUpDown or ComboBox or Button)
            return;
        if (MainTabs.SelectedItem is not TabItem { Content: Control content }) return;
        var playback = content.GetVisualDescendants().OfType<PlaybackBar>().FirstOrDefault();
        if (playback?.Engine is { Steps.Count: > 0 } engine)
        {
            engine.TogglePlay();
            e.Handled = true;
        }
    }
}
