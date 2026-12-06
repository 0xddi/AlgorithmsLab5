using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GraphLab.Controls;
using GraphLab.Views;

namespace GraphLab;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == MainTabs) TraversalFileActions.IsVisible = ActiveTraversal is not null;
        };
        TraversalFileActions.IsVisible = ActiveTraversal is not null;
    }

    private GraphEditorView? ActiveTraversal => (MainTabs.SelectedItem as TabItem)?.Content as GraphEditorView;

    private async void OpenTraversalGraph(object? sender, RoutedEventArgs e)
    {
        if (ActiveTraversal is { } traversal) await traversal.OpenGraphAsync();
    }

    private async void SaveTraversalGraph(object? sender, RoutedEventArgs e)
    {
        if (ActiveTraversal is { } traversal) await traversal.SaveGraphAsync();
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
