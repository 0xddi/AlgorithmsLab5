using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using GraphLab.Models;

namespace GraphLab.Controls;

public partial class GraphToolbox : UserControl
{
    private GraphView? _canvas;
    private bool _syncing;
    private bool _syncingModel;
    private GraphValueKind _valueKind = GraphValueKind.Weight;
    private bool _showDirected;
    private readonly Dictionary<Guid, Point> _defaultPositions = new();

    public GraphToolbox()
    {
        InitializeComponent();

        SelectModeButton.Click += (_, _) => SetMode(GraphEditMode.Select);
        AddNodeButton.Click += (_, _) => SetMode(GraphEditMode.AddNode);
        AddEdgeButton.Click += (_, _) => SetMode(GraphEditMode.AddEdge);
        DeleteModeButton.Click += (_, _) => SetMode(GraphEditMode.Delete);

        ValueBox.PropertyChanged += (_, args) =>
        {
            if (args.Property != NumericUpDown.ValueProperty || _canvas is null) return;
            _canvas.NewEdgeValue = (double)(ValueBox.Value ?? 5);
        };

        LayoutButton.Click += (_, _) =>
        {
            if (_canvas?.Model is not { Nodes.Count: > 0 } model) return;
            if (LayoutBox.SelectedIndex == 0)
            {
                bool changed = false;
                foreach (var node in model.Nodes)
                {
                    var position = _defaultPositions[node.Id];
                    if (node.X == position.X && node.Y == position.Y) continue;
                    node.X = position.X;
                    node.Y = position.Y;
                    changed = true;
                }
                if (!changed) return;
            }
            else
            {
                var kind = LayoutBox.SelectedIndex switch
                {
                    2 => LayoutKind.Grid,
                    3 => LayoutKind.Force,
                    _ => LayoutKind.Circle
                };
                GraphLayout.Apply(model, kind);
            }
            _canvas.NotifyPositionsEdited("Раскладка вершин изменена");
        };

        SampleButton.Click += async (_, _) =>
        {
            if (await ConfirmReplacementAsync("Загрузить пример", "Пример заменит текущий граф."))
                SampleRequested?.Invoke(this, EventArgs.Empty);
        };
        ClearButton.Click += async (_, _) =>
        {
            if (await ConfirmReplacementAsync("Очистить граф", "Все вершины и рёбра будут удалены."))
                ClearRequested?.Invoke(this, EventArgs.Empty);
        };

        DirectedCheck.Click += (_, _) =>
        {
            if (_syncingModel || !_showDirected || _canvas?.Model is null) return;
            bool directed = DirectedCheck.IsChecked == true;
            if (_canvas.Model.Directed == directed) return;
            _canvas.Model.Directed = directed;
            _canvas.NotifyGraphEdited(directed ? "Граф стал ориентированным" : "Граф стал неориентированным");
        };
    }

    public event EventHandler? SampleRequested;
    public event EventHandler? ClearRequested;

    private async Task<bool> ConfirmReplacementAsync(string action, string consequence)
    {
        if (_canvas?.HasUnsavedChanges != true) return true;
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;

        var cancel = new Button { Content = "Отмена", IsCancel = true };
        var confirm = new Button { Content = action, Classes = { "danger" } };
        var dialog = new Window
        {
            Title = "Несохранённые изменения",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"В графе есть несохранённые изменения. {consequence}",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, confirm }
                    }
                }
            }
        };
        dialog.Opened += (_, _) => cancel.Focus();
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(owner);
    }

    public void Attach(GraphView canvas, GraphValueKind valueKind, bool showDirected, bool showValue = true)
    {
        _canvas = canvas;
        _valueKind = valueKind;
        _showDirected = showDirected;
        ValueLabel.Text = valueKind == GraphValueKind.Capacity ? "Пропускная способность" : "Вес ребра";
        ValueBox.IsVisible = showValue;
        ValueLabel.IsVisible = showValue;
        DirectedCheck.IsVisible = showDirected;
        canvas.NewEdgeValueKind = valueKind;
        canvas.NewEdgeValue = (double)(ValueBox.Value ?? 5);
        canvas.GraphEdited += _ => RememberDefaultPositions();
        SetMode(GraphEditMode.Select);
        RefreshModelState();
    }

    public void RefreshModelState()
    {
        _defaultPositions.Clear();
        RememberDefaultPositions();
        LayoutBox.SelectedIndex = 0;

        _syncingModel = true;
        try
        {
            if (DirectedCheck.IsVisible)
                DirectedCheck.IsChecked = _canvas?.Model?.Directed == true;
        }
        finally
        {
            _syncingModel = false;
        }
    }

    private void RememberDefaultPositions()
    {
        if (_canvas?.Model is not { } model) return;
        foreach (var node in model.Nodes)
            _defaultPositions.TryAdd(node.Id, new Point(node.X, node.Y));
    }

    private void SetMode(GraphEditMode mode)
    {
        if (_syncing) return;
        _syncing = true;
        SelectModeButton.IsChecked = mode == GraphEditMode.Select;
        AddNodeButton.IsChecked = mode == GraphEditMode.AddNode;
        AddEdgeButton.IsChecked = mode == GraphEditMode.AddEdge;
        DeleteModeButton.IsChecked = mode == GraphEditMode.Delete;
        _syncing = false;
        if (_canvas is not null) _canvas.EditMode = mode;
    }
}
