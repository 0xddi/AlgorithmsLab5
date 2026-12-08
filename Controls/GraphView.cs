using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using GraphLab.Models;
using GraphLab.Playback;

namespace GraphLab.Controls;

public enum GraphEditMode
{
    Select,
    AddNode,
    AddEdge,
    Delete
}

public enum EdgeLabelKind
{
    None,
    Weight,
    Capacity,
    CapacityFlow
}

public sealed class GraphView : Control
{
    private const double NodeRadius = 26;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(33);
    private static readonly Typeface UiTypeface = new("Inter", FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface UiRegular = new("Inter", FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface MonoTypeface = new("Cascadia Mono", FontStyle.Normal, FontWeight.SemiBold);

    private static readonly Color PathColor = Color.Parse("#8DC9BD");
    private static readonly Color AcceptedColor = Color.Parse("#5DB8A6");
    private static readonly Color ActiveColor = Color.Parse("#CC785C");
    private static readonly Color RejectedColor = Color.Parse("#E8827D");
    private static readonly Color FrontierColor = Color.Parse("#E8A55A");
    private static readonly Color EdgeColor = Color.Parse("#756E65");
    private static readonly Color NodeFill = Color.Parse("#252320");
    private static readonly Color NodeBorder = Color.Parse("#847D73");
    private static readonly Color TextMain = Color.Parse("#FAF9F5");
    private static readonly Color TextMuted = Color.Parse("#B9B5AB");

    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor CrossCursor = new(StandardCursorType.Cross);
    private static readonly Cursor SizeAllCursor = new(StandardCursorType.SizeAll);

    private readonly DispatcherTimer _timer;
    private readonly Dictionary<Guid, Point> _displayPositions = new();
    private GraphModel? _model;
    private GraphEditMode _editMode = GraphEditMode.Select;
    private EdgeLabelKind _edgeLabelKind = EdgeLabelKind.Weight;
    private StepVisual? _visual;
    private StepVisual? _previousVisual;
    private long _highlightStarted;
    private double _highlightProgress = 1;
    private GraphNode? _selectedNode;
    private GraphEdge? _selectedEdge;
    private Guid? _pendingFrom;
    private GraphNode? _dragNode;
    private Point _dragStartScreen;
    private bool _dragMoved;
    private Point _pointerScreen;
    private Guid? _hoverNode;
    private Guid? _hoverEdge;
    private double _scale = 1;
    private Point _offset;
    private double _phase;
    private double _particlePathStartPhase;
    private double _newEdgeValue = 5;
    private long _savedRevision;
    private bool _dialogOpen;

    public GraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = ArrowCursor;
        _timer = new DispatcherTimer
        {
            Interval = IdleInterval
        };
        _timer.Tick += OnTimerTick;
        DoubleTapped += (_, _) => HandleDoubleTap();
    }

    public event Action<string>? GraphEdited;
    public event Action<string>? StatusMessage;
    public event EventHandler? SelectionChanged;

    public GraphModel? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value)) return;
            if (_model != null) _model.Changed -= OnModelChanged;
            _model = value;
            _savedRevision = ++EditRevision;
            if (_model != null) _model.Changed += OnModelChanged;
            _displayPositions.Clear();
            if (_model != null)
            {
                foreach (var node in _model.Nodes)
                    _displayPositions[node.Id] = new Point(node.X, node.Y);
            }
            _selectedNode = null;
            _selectedEdge = null;
            _pendingFrom = null;
            _dragNode = null;
            ClearVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            StatusMessage?.Invoke("Холст готов. Выберите режим редактирования или запустите алгоритм.");
            InvalidateVisual();
        }
    }

    public GraphEditMode EditMode
    {
        get => _editMode;
        set
        {
            if (_editMode == value) return;
            _editMode = value;
            _pendingFrom = null;
            _hoverNode = null;
            _hoverEdge = null;
            Cursor = value is GraphEditMode.Delete or GraphEditMode.AddNode ? CrossCursor : ArrowCursor;
            StatusMessage?.Invoke(value switch
            {
                GraphEditMode.Select => "Режим выбора: перетаскивайте вершины, кликайте по элементам для инспектора.",
                GraphEditMode.AddNode => "Кликните по пустому месту холста, чтобы добавить вершину.",
                GraphEditMode.AddEdge => "Кликните по первой вершине, затем по второй, чтобы создать ребро.",
                GraphEditMode.Delete => "Кликните по вершине или ребру, чтобы удалить их.",
                _ => ""
            });
            InvalidateVisual();
        }
    }

    public EdgeLabelKind EdgeLabelKind
    {
        get => _edgeLabelKind;
        set
        {
            _edgeLabelKind = value;
            InvalidateVisual();
        }
    }

    public double NewEdgeValue
    {
        get => _newEdgeValue;
        set => _newEdgeValue = Math.Max(0.01, value);
    }

    public GraphValueKind NewEdgeValueKind { get; set; } = GraphValueKind.Weight;

    public GraphNode? SelectedNode => _selectedNode;
    public GraphEdge? SelectedEdge => _selectedEdge;
    public long EditRevision { get; private set; }
    public bool HasUnsavedChanges => EditRevision != _savedRevision;

    public void MarkUnsaved() => EditRevision++;

    public void MarkSaved(long revision)
    {
        if (EditRevision == revision) _savedRevision = revision;
    }

    public void SetVisual(StepVisual? visual)
    {
        if (ReferenceEquals(_visual, visual)) return;
        if (visual is null)
        {
            ClearVisual();
            return;
        }
        if (MotionSettings.Enabled)
        {
            _previousVisual = _visual;
            _highlightStarted = Stopwatch.GetTimestamp();
            _highlightProgress = 0;
            _timer.Interval = FrameInterval;
        }
        if (visual.ParticlePath is { Count: > 0 })
            _particlePathStartPhase = _phase;
        _visual = visual;
        InvalidateVisual();
    }

    public void ClearVisual()
    {
        _previousVisual = null;
        _highlightProgress = 1;
        _visual = null;
        InvalidateVisual();
    }

    public void SelectNode(GraphNode? node)
    {
        _selectedNode = node;
        _selectedEdge = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void SelectEdge(GraphEdge? edge)
    {
        _selectedEdge = edge;
        _selectedNode = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void ClearSelection()
    {
        if (_selectedNode is null && _selectedEdge is null) return;
        _selectedNode = null;
        _selectedEdge = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void DeleteSelection()
    {
        if (_model is null) return;
        if (_selectedNode is not null)
        {
            string label = _selectedNode.Label;
            _model.RemoveNode(_selectedNode.Id);
            _selectedNode = null;
            _selectedEdge = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            NotifyGraphEdited($"Вершина {label} удалена");
        }
        else if (_selectedEdge is not null)
        {
            _model.RemoveEdge(_selectedEdge.Id);
            _selectedEdge = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            NotifyGraphEdited("Ребро удалено");
        }
    }

    public void NotifyGraphEdited(string message)
    {
        MarkUnsaved();
        _model?.NotifyChanged();
        GraphEdited?.Invoke(message);
        StatusMessage?.Invoke(message);
        InvalidateVisual();
    }

    public void NotifyPositionsEdited(string message)
    {
        MarkUnsaved();
        _model?.NotifyChanged();
        if (!MotionSettings.Enabled && _model is not null)
        {
            foreach (var node in _model.Nodes)
                _displayPositions[node.Id] = new Point(node.X, node.Y);
        }
        StatusMessage?.Invoke(message);
        InvalidateVisual();
    }

    private void OpenNodeMenu(GraphNode node)
    {
        if (_model is null) return;

        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem
        {
            Header = $"Вершина «{node.Label}»",
            IsEnabled = false,
            FontWeight = FontWeight.SemiBold
        });
        menu.Items.Add(new Separator());

        var edit = new MenuItem { Header = "Изменить метку…" };
        edit.Click += (_, _) => _ = EditNodeAsync(node);
        menu.Items.Add(edit);

        var delete = new MenuItem { Header = "Удалить вершину" };
        delete.Click += (_, _) => DeleteNodeFromMenu(node);
        menu.Items.Add(delete);

        menu.Open(this);
    }

    private void OpenEdgeMenu(GraphEdge edge)
    {
        if (_model is not { } model) return;

        string from = model.FindNode(edge.From)?.Label ?? "?";
        string to = model.FindNode(edge.To)?.Label ?? "?";
        string title = edge.From == edge.To
            ? $"Петля «{from}»"
            : model.Directed ? $"{from} → {to}" : $"{from} - {to}";
        string valueLabel = NewEdgeValueKind == GraphValueKind.Capacity ? "пропускную способность" : "вес";

        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem
        {
            Header = title,
            IsEnabled = false,
            FontWeight = FontWeight.SemiBold
        });
        menu.Items.Add(new Separator());

        var edit = new MenuItem { Header = $"Изменить {valueLabel}…" };
        edit.Click += (_, _) => _ = EditEdgeValueAsync(edge);
        menu.Items.Add(edit);

        if (model.Directed && edge.From != edge.To)
        {
            var reverse = new MenuItem { Header = "Перевернуть направление" };
            reverse.Click += (_, _) => ReverseEdge(edge);
            menu.Items.Add(reverse);
        }

        menu.Items.Add(new Separator());
        var delete = new MenuItem { Header = "Удалить ребро" };
        delete.Click += (_, _) => DeleteEdgeFromMenu(edge);
        menu.Items.Add(delete);

        menu.Open(this);
    }

    private void DeleteNodeFromMenu(GraphNode node)
    {
        if (_model is null) return;
        string label = node.Label;
        _model.RemoveNode(node.Id);
        _selectedNode = null;
        _selectedEdge = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        NotifyGraphEdited($"Вершина {label} удалена");
    }

    private void DeleteEdgeFromMenu(GraphEdge edge)
    {
        if (_model is null) return;
        _model.RemoveEdge(edge.Id);
        _selectedEdge = null;
        _selectedNode = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        NotifyGraphEdited("Ребро удалено");
    }

    private void ReverseEdge(GraphEdge edge)
    {
        if (_model is not { Directed: true } model || edge.From == edge.To) return;
        if (model.Edges.Any(e => e.Id != edge.Id && e.From == edge.To && e.To == edge.From))
        {
            StatusMessage?.Invoke("Обратное ребро уже существует - направление не изменено.");
            return;
        }

        string oldFrom = model.FindNode(edge.From)?.Label ?? "?";
        string oldTo = model.FindNode(edge.To)?.Label ?? "?";
        (edge.From, edge.To) = (edge.To, edge.From);
        edge.Flow = 0;
        NotifyGraphEdited($"Направление ребра изменено: {oldTo} → {oldFrom}");
    }

    private void HandleDoubleTap()
    {
        if (_model is null || _editMode != GraphEditMode.Select || _dialogOpen) return;

        var node = HitNode(_pointerScreen);
        if (node is not null)
        {
            SelectNode(node);
            Dispatcher.UIThread.Post(() => _ = EditNodeAsync(node), DispatcherPriority.Background);
            return;
        }

        var edge = HitEdge(_pointerScreen);
        if (edge is not null)
        {
            SelectEdge(edge);
            Dispatcher.UIThread.Post(() => _ = EditEdgeValueAsync(edge), DispatcherPriority.Background);
        }
    }

    private async Task EditNodeAsync(GraphNode node)
    {
        if (_model is null || _dialogOpen) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        _dialogOpen = true;
        try
        {
            string? newLabel = null;
            var input = new TextBox
            {
                Text = node.Label,
                PlaceholderText = "Метка вершины",
                MaxLength = 24
            };
            var error = new TextBlock
            {
                Text = "Метка не может быть пустой.",
                IsVisible = false,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.Parse("#C0392B"))
            };

            var dialog = BuildEditDialog($"Вершина «{node.Label}»", "Новая метка", input, error,
                out var apply, out var cancel);

            void ApplyLabel()
            {
                string text = input.Text?.Trim() ?? "";
                if (text.Length == 0)
                {
                    error.IsVisible = true;
                    input.Focus();
                    return;
                }
                newLabel = text;
                dialog.Close(true);
            }

            apply.Click += (_, _) => ApplyLabel();
            cancel.Click += (_, _) => dialog.Close(false);
            dialog.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    ApplyLabel();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    dialog.Close(false);
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
            dialog.Opened += (_, _) =>
            {
                input.Focus();
                input.SelectAll();
            };

            bool accepted = await dialog.ShowDialog<bool>(owner);
            if (!accepted || newLabel is null || _model is null) return;

            var current = _model.FindNode(node.Id);
            if (current is null || current.Label == newLabel) return;
            current.Label = newLabel;
            NotifyGraphEdited($"Метка вершины изменена: «{newLabel}»");
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task EditEdgeValueAsync(GraphEdge edge)
    {
        if (_model is null || _dialogOpen) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        _dialogOpen = true;
        try
        {
            var model = _model;
            var kind = NewEdgeValueKind;
            double oldValue = model.GetValue(edge, kind);
            string from = model.FindNode(edge.From)?.Label ?? "?";
            string to = model.FindNode(edge.To)?.Label ?? "?";
            string edgeTitle = edge.From == edge.To
                ? $"Петля «{from}»"
                : model.Directed ? $"{from} → {to}" : $"{from} - {to}";
            string valueLabel = kind == GraphValueKind.Capacity ? "Пропускная способность" : "Вес ребра";

            var input = new NumericUpDown
            {
                Minimum = 0.1m,
                Maximum = 99999m,
                Increment = 1m,
                Value = (decimal)oldValue,
                FormatString = "0.##",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var error = new TextBlock
            {
                Text = "Значение должно быть больше нуля.",
                IsVisible = false,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.Parse("#C0392B"))
            };

            var dialog = BuildEditDialog(edgeTitle, valueLabel, input, error,
                out var apply, out var cancel);

            double? newValue = null;
            void ApplyValue()
            {
                double value = (double)(input.Value ?? 0m);
                if (value <= 0)
                {
                    error.IsVisible = true;
                    return;
                }
                newValue = Math.Round(value, 2);
                dialog.Close(true);
            }

            apply.Click += (_, _) => ApplyValue();
            cancel.Click += (_, _) => dialog.Close(false);
            dialog.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    ApplyValue();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    dialog.Close(false);
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
            dialog.Opened += (_, _) => input.Focus();

            bool accepted = await dialog.ShowDialog<bool>(owner);
            if (!accepted || newValue is null || _model is null) return;

            var current = _model.FindEdge(edge.Id);
            if (current is null) return;
            if (Math.Abs(model.GetValue(current, kind) - newValue.Value) < 0.0001) return;

            model.SetValue(current, kind, newValue.Value);
            current.Flow = 0;
            NotifyGraphEdited(kind == GraphValueKind.Capacity
                ? $"Пропускная способность ребра изменена: {newValue.Value:0.##}"
                : $"Вес ребра изменён: {newValue.Value:0.##}");
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private Window BuildEditDialog(string title, string fieldLabel, Control input, TextBlock error,
        out Button apply, out Button cancel)
    {
        apply = new Button { Content = "Применить", Classes = { "primary" } };
        cancel = new Button { Content = "Отмена" };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);

        var panel = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 9
        };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold
        });
        panel.Children.Add(new TextBlock { Text = fieldLabel, Classes = { "tiny" } });
        panel.Children.Add(input);
        panel.Children.Add(error);
        panel.Children.Add(buttons);

        return new Window
        {
            Title = title,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
    }

    private void OnModelChanged(object? sender, EventArgs e)
    {
        if (_model is null) return;
        if (_selectedNode is not null && !_model.Nodes.Any(n => n.Id == _selectedNode.Id))
            _selectedNode = null;
        if (_selectedEdge is not null && !_model.Edges.Any(x => x.Id == _selectedEdge.Id))
            _selectedEdge = null;
        if (_pendingFrom.HasValue && _model.FindNode(_pendingFrom.Value) is null)
            _pendingFrom = null;

        var alive = new HashSet<Guid>(_model.Nodes.Select(n => n.Id));
        foreach (var id in _displayPositions.Keys.Where(id => !alive.Contains(id)).ToList())
            _displayPositions.Remove(id);
        foreach (var node in _model.Nodes)
        {
            if (!_displayPositions.ContainsKey(node.Id))
                _displayPositions[node.Id] = new Point(node.X, node.Y);
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _phase += _timer.Interval.TotalSeconds;
        bool highlighting = _highlightProgress < 1;
        if (highlighting)
        {
            double elapsed = Math.Clamp(Stopwatch.GetElapsedTime(_highlightStarted).TotalMilliseconds / 180, 0, 1);
            _highlightProgress = 1 - (1 - elapsed) * (1 - elapsed);
        }
        bool fast = _highlightProgress < 1;
        if (!fast) _previousVisual = null;
        if (_model is null) return;

        bool moving = false;
        foreach (var node in _model.Nodes)
        {
            if (!_displayPositions.TryGetValue(node.Id, out var display))
            {
                _displayPositions[node.Id] = new Point(node.X, node.Y);
                continue;
            }
            double dx = node.X - display.X;
            double dy = node.Y - display.Y;
            if (Math.Abs(dx) > 0.2 || Math.Abs(dy) > 0.2)
            {
                _displayPositions[node.Id] = new Point(display.X + dx * 0.18, display.Y + dy * 0.18);
                moving = true;
            }
            else if (display.X != node.X || display.Y != node.Y)
            {
                _displayPositions[node.Id] = new Point(node.X, node.Y);
            }
        }

        bool animated = _pendingFrom.HasValue || _dragNode is not null;
        animated |= _visual is not null && (_visual.PathEdges.Count > 0 || _visual.ActiveEdges.Count > 0);
        var interval = moving || fast ? FrameInterval : IdleInterval;
        if (_timer.Interval != interval) _timer.Interval = interval;
        if (moving || animated || highlighting) InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (MotionSettings.Enabled) _timer.Start();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_model is null) return;
        var point = e.GetCurrentPoint(this);
        var screen = point.Position;
        _pointerScreen = screen;

        if (point.Properties.IsRightButtonPressed)
        {
            var contextNode = HitNode(screen);
            var contextEdge = contextNode is null ? HitEdge(screen) : null;
            if (contextNode is not null)
            {
                SelectNode(contextNode);
                OpenNodeMenu(contextNode);
            }
            else if (contextEdge is not null)
            {
                SelectEdge(contextEdge);
                OpenEdgeMenu(contextEdge);
            }
            else
            {
                ClearSelection();
            }
            e.Handled = true;
            return;
        }

        if (!point.Properties.IsLeftButtonPressed) return;

        var world = ScreenToWorld(screen);
        var node = HitNode(screen);
        var edge = node is null ? HitEdge(screen) : null;

        switch (_editMode)
        {
            case GraphEditMode.Select:
                if (node is not null)
                {
                    SelectNode(node);
                    _dragNode = node;
                    _dragStartScreen = screen;
                    _dragMoved = false;
                    if (_displayPositions.ContainsKey(node.Id))
                        _displayPositions[node.Id] = new Point(node.X, node.Y);
                    e.Pointer.Capture(this);
                    Cursor = SizeAllCursor;
                }
                else if (edge is not null)
                {
                    SelectEdge(edge);
                }
                else
                {
                    ClearSelection();
                }
                break;

            case GraphEditMode.AddNode:
                if (node is not null)
                {
                    SelectNode(node);
                }
                else if (IsInsideWorld(world))
                {
                    var created = _model.AddNode(null, world.X, world.Y);
                    _displayPositions[created.Id] = new Point(created.X, created.Y);
                    SelectNode(created);
                    NotifyGraphEdited($"Добавлена вершина {created.Label}");
                }
                break;

            case GraphEditMode.AddEdge:
                if (node is null)
                {
                    if (_pendingFrom.HasValue)
                    {
                        _pendingFrom = null;
                        StatusMessage?.Invoke("Создание ребра отменено.");
                        InvalidateVisual();
                    }
                    break;
                }

                if (!_pendingFrom.HasValue)
                {
                    _pendingFrom = node.Id;
                    SelectNode(node);
                    StatusMessage?.Invoke($"Первая вершина: {node.Label}. Теперь кликните по второй вершине.");
                    InvalidateVisual();
                }
                else
                {
                    var fromId = _pendingFrom.Value;
                    var created = _model.AddEdge(fromId, node.Id, _newEdgeValue, NewEdgeValueKind);
                    _pendingFrom = null;
                    if (created is null)
                    {
                        StatusMessage?.Invoke("Такое ребро уже существует (или недопустимо).");
                    }
                    else
                    {
                        SelectEdge(created);
                        NotifyGraphEdited("Ребро добавлено");
                    }
                    InvalidateVisual();
                }
                break;

            case GraphEditMode.Delete:
                if (node is not null)
                {
                    string label = node.Label;
                    _model.RemoveNode(node.Id);
                    _pendingFrom = null;
                    ClearSelection();
                    NotifyGraphEdited($"Вершина {label} удалена");
                }
                else if (edge is not null)
                {
                    _model.RemoveEdge(edge.Id);
                    ClearSelection();
                    NotifyGraphEdited("Ребро удалено");
                }
                break;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_model is null) return;
        var screen = e.GetPosition(this);
        _pointerScreen = screen;

        if (_dragNode is not null && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (Math.Abs(screen.X - _dragStartScreen.X) > 2 || Math.Abs(screen.Y - _dragStartScreen.Y) > 2)
                _dragMoved = true;
            var world = ScreenToWorld(screen);
            _dragNode.X = GraphModel.ClampX(world.X);
            _dragNode.Y = GraphModel.ClampY(world.Y);
            _displayPositions[_dragNode.Id] = new Point(_dragNode.X, _dragNode.Y);
            Cursor = SizeAllCursor;
            InvalidateVisual();
            return;
        }

        var node = HitNode(screen);
        var edge = node is null ? HitEdge(screen) : null;
        var newHoverNode = node?.Id;
        var newHoverEdge = edge?.Id;
        if (newHoverNode != _hoverNode || newHoverEdge != _hoverEdge)
        {
            _hoverNode = newHoverNode;
            _hoverEdge = newHoverEdge;
            InvalidateVisual();
        }

        Cursor = _editMode == GraphEditMode.Delete
            ? CrossCursor
            : _pendingFrom.HasValue
                ? HandCursor
                : node is not null || edge is not null
                    ? HandCursor
                    : _editMode == GraphEditMode.AddNode ? CrossCursor : ArrowCursor;

        if (_pendingFrom.HasValue) InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragNode is not null)
        {
            var node = _dragNode;
            _dragNode = null;
            e.Pointer.Capture(null);
            if (_dragMoved) NotifyPositionsEdited($"Положение вершины {node.Label} изменено");
            Cursor = _editMode is GraphEditMode.Delete or GraphEditMode.AddNode ? CrossCursor : HandCursor;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverNode = null;
        _hoverEdge = null;
        Cursor = _editMode is GraphEditMode.Delete or GraphEditMode.AddNode ? CrossCursor : ArrowCursor;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            if (_pendingFrom.HasValue)
            {
                _pendingFrom = null;
                StatusMessage?.Invoke("Создание ребра отменено.");
                InvalidateVisual();
                e.Handled = true;
            }
            else if (_selectedNode is not null || _selectedEdge is not null)
            {
                ClearSelection();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Delete || e.Key == Key.Back)
        {
            if (_selectedNode is not null || _selectedEdge is not null)
            {
                DeleteSelection();
                e.Handled = true;
            }
        }
    }

    private bool IsInsideWorld(Point world) =>
        world.X >= GraphModel.Margin && world.X <= GraphModel.WorldWidth - GraphModel.Margin &&
        world.Y >= GraphModel.Margin && world.Y <= GraphModel.WorldHeight - GraphModel.Margin;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        EnsureViewport();
        if (Bounds.Width <= 1 || Bounds.Height <= 1) return;

        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        if (_model is null) return;

        var nodesById = _model.Nodes.ToDictionary(n => n.Id);
        DrawEdges(context, nodesById);
        DrawPendingEdge(context, nodesById);
        DrawNodes(context);
    }

    private void EnsureViewport()
    {
        double availableWidth = Math.Max(1, Bounds.Width - 24);
        double availableHeight = Math.Max(1, Bounds.Height - 24);
        _scale = Math.Min(availableWidth / GraphModel.WorldWidth, availableHeight / GraphModel.WorldHeight);
        if (!double.IsFinite(_scale) || _scale <= 0) _scale = 1;
        _scale = Math.Clamp(_scale, 0.25, 1.7);
        double w = GraphModel.WorldWidth * _scale;
        double h = GraphModel.WorldHeight * _scale;
        _offset = new Point((Bounds.Width - w) / 2, (Bounds.Height - h) / 2);
    }

    private Point ToScreen(Point world) => new(_offset.X + world.X * _scale, _offset.Y + world.Y * _scale);
    private Point ScreenToWorld(Point screen) => new((screen.X - _offset.X) / _scale, (screen.Y - _offset.Y) / _scale);
    private double ScreenRadius => Math.Clamp(NodeRadius * _scale, 13, 32);

    private Point GetDisplayPosition(GraphNode node)
    {
        return _displayPositions.TryGetValue(node.Id, out var p) ? p : new Point(node.X, node.Y);
    }

    private EdgeGeometry? GetEdgeGeometry(GraphEdge edge, IReadOnlyDictionary<Guid, GraphNode> nodes)
    {
        if (!nodes.TryGetValue(edge.From, out var from) || !nodes.TryGetValue(edge.To, out var to))
            return null;
        var a = ToScreen(GetDisplayPosition(from));
        if (from.Id == to.Id) return GetLoopGeometry(a);

        var b = ToScreen(GetDisplayPosition(to));
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return null;

        double nx = -dy / length;
        double ny = dx / length;
        double offset = 0;
        if (_model is { Directed: true })
        {
            var reverse = _model.Edges.FirstOrDefault(x => x.From == edge.To && x.To == edge.From);
            if (reverse is not null)
            {
                offset = edge.Id.CompareTo(reverse.Id) < 0 ? 8 : -8;
            }
        }

        var aa = new Point(a.X + nx * offset, a.Y + ny * offset);
        var bb = new Point(b.X + nx * offset, b.Y + ny * offset);
        dx = bb.X - aa.X;
        dy = bb.Y - aa.Y;
        length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return null;
        double ux = dx / length;
        double uy = dy / length;

        double radius = ScreenRadius;
        double arrowTrim = _model is { Directed: true } ? 9 : 0;
        var start = new Point(aa.X + ux * radius, aa.Y + uy * radius);
        var end = new Point(bb.X - ux * (radius + arrowTrim), bb.Y - uy * (radius + arrowTrim));
        return new EdgeGeometry(start, end, nx, ny, ux, uy);
    }

    private EdgeGeometry GetLoopGeometry(Point center)
    {
        double radius = ScreenRadius;
        var start = new Point(center.X + radius * 0.7, center.Y - radius * 0.7);
        var end = new Point(center.X + radius * 0.7, center.Y + radius * 0.7);
        var firstControl = new Point(center.X + radius * 3.2, center.Y - radius * 1.75);
        var secondControl = new Point(firstControl.X, center.Y + radius * 1.75);
        var tangent = end - secondControl;
        double length = Math.Sqrt(tangent.X * tangent.X + tangent.Y * tangent.Y);
        double ux = tangent.X / length;
        double uy = tangent.Y / length;
        var curve = new StreamGeometry();
        using (var path = curve.Open())
        {
            path.BeginFigure(start, false);
            path.CubicBezierTo(firstControl, secondControl, end);
            path.EndFigure(false);
        }

        var labelPosition = new Point(start.X * 0.25 + firstControl.X * 0.75 + 10, center.Y);
        return new EdgeGeometry(start, end, -uy, ux, ux, uy, curve, labelPosition);
    }

    private static void DrawEdgeStroke(DrawingContext context, Pen pen, EdgeGeometry geometry)
    {
        if (geometry.Curve is { } curve)
            context.DrawGeometry(null, pen, curve);
        else
            context.DrawLine(pen, geometry.Start, geometry.End);
    }

    private void DrawEdges(DrawingContext context, IReadOnlyDictionary<Guid, GraphNode> nodes)
    {
        if (_model is null) return;

        var particlePath = _visual?.ParticlePath;
        var pathGeometry = MotionSettings.Enabled && particlePath is { Count: > 0 }
            ? new Dictionary<Guid, (Guid From, Point Start, Point End)>()
            : null;

        foreach (var edge in _model.Edges)
        {
            var geometry = GetEdgeGeometry(edge, nodes);
            if (geometry is null) continue;
            var g = geometry.Value;

            bool isPath = _visual?.PathEdges.Contains(edge.Id) == true;
            bool isPathNode = _visual?.PathNodes.Contains(edge.From) == true && _visual?.PathNodes.Contains(edge.To) == true;
            bool isAccepted = _visual?.AcceptedEdges.Contains(edge.Id) == true;
            bool isRejected = _visual?.RejectedEdges.Contains(edge.Id) == true;
            bool isBack = _visual?.BackEdges.Contains(edge.Id) == true;
            bool isActive = !isBack && !isRejected && _visual?.ActiveEdges.Contains(edge.Id) == true;
            bool isSelected = _selectedEdge?.Id == edge.Id;
            bool isHover = _hoverEdge == edge.Id;

            Color color;
            double width;
            IDashStyle? dash = null;
            bool glow = false;

            if (isPath)
            {
                color = PathColor;
                width = 4.2;
                glow = true;
                if (isBack) dash = new DashStyle(new double[] { 4, 3 }, 0);
            }
            else if (isActive)
            {
                color = ActiveColor;
                width = 3.6;
                glow = true;
                dash = new DashStyle(new double[] { 5, 3 }, _phase * 20 % 8);
            }
            else if (isBack)
            {
                color = FrontierColor;
                width = 2.6;
                dash = new DashStyle(new double[] { 3, 3 }, 0);
            }
            else if (isRejected)
            {
                color = RejectedColor;
                width = 2.4;
                dash = new DashStyle(new double[] { 4, 3 }, 0);
            }
            else if (isSelected)
            {
                color = Color.Parse("#F8FAFC");
                width = 3.6;
                glow = true;
            }
            else if (isAccepted)
            {
                color = AcceptedColor;
                width = 3.1;
                glow = true;
            }
            else if (isPathNode)
            {
                color = Color.Parse("#4D6B64");
                width = 2.2;
            }
            else
            {
                color = isHover ? Color.Parse("#B9B5AB") : EdgeColor;
                width = isHover ? 2.6 : 2.0;
            }

            if (glow)
            {
                bool entering = !isSelected && _highlightProgress < 1 &&
                    (isPath && _previousVisual?.PathEdges.Contains(edge.Id) != true ||
                     isActive && _previousVisual?.ActiveEdges.Contains(edge.Id) != true ||
                     isAccepted && _previousVisual?.AcceptedEdges.Contains(edge.Id) != true);
                double progress = entering ? _highlightProgress : 1;
                var glowBrush = new SolidColorBrush(Color.FromArgb((byte)(42 * progress), color.R, color.G, color.B));
                var glowPen = new Pen(glowBrush, width + 3 + 4 * progress, dash, PenLineCap.Round);
                DrawEdgeStroke(context, glowPen, g);
            }

            var brush = new SolidColorBrush(color);
            var pen = new Pen(brush, width, dash, PenLineCap.Round);
            DrawEdgeStroke(context, pen, g);

            if (_model.Directed)
            {
                double arrowLength = Math.Max(8, ScreenRadius * 0.42);
                double arrowWidth = arrowLength * 0.55;
                var tip = g.End;
                var baseCenter = new Point(tip.X - g.Ux * arrowLength, tip.Y - g.Uy * arrowLength);
                var p1 = new Point(baseCenter.X + g.Nx * arrowWidth, baseCenter.Y + g.Ny * arrowWidth);
                var p2 = new Point(baseCenter.X - g.Nx * arrowWidth, baseCenter.Y - g.Ny * arrowWidth);
                var geo = new StreamGeometry();
                using (var geoContext = geo.Open())
                {
                    geoContext.BeginFigure(tip, true);
                    geoContext.LineTo(p1);
                    geoContext.LineTo(p2);
                    geoContext.EndFigure(true);
                }
                context.DrawGeometry(brush, null, geo);
            }

            if (isPath && MotionSettings.Enabled)
            {
                if (particlePath is null)
                    DrawFlowParticles(context, g, isBack);
                else if (pathGeometry is not null && (g.End.X - g.Start.X) * g.Ux + (g.End.Y - g.Start.Y) * g.Uy > 0)
                    pathGeometry[edge.Id] = (edge.From, g.Start, g.End);
            }

            DrawEdgeLabel(context, edge, g, isPath, isActive, isAccepted, isRejected, isBack, isSelected);
        }

        if (pathGeometry is not null && particlePath is not null)
        {
            var core = new SolidColorBrush(Color.FromArgb(230, 236, 254, 255));
            foreach (var point in GetPathParticlePositions(particlePath, pathGeometry))
                context.DrawEllipse(core, null, point, 2.8, 2.8);
        }
    }

    private IEnumerable<Point> GetPathParticlePositions(
        IReadOnlyList<(Guid EdgeId, Guid From)> path,
        IReadOnlyDictionary<Guid, (Guid From, Point Start, Point End)> geometry)
    {
        const double speed = 110;
        const double spacing = 72;
        double travel = (_phase - _particlePathStartPhase) * speed;
        double nextParticle = travel % spacing;
        double offset = 0;
        Point? previousEnd = null;
        foreach (var (edgeId, from) in path)
        {
            if (!geometry.TryGetValue(edgeId, out var segment)) continue;
            var (start, end) = segment.From == from ? (segment.Start, segment.End) : (segment.End, segment.Start);
            if (previousEnd is { } point) offset += double.Hypot(start.X - point.X, start.Y - point.Y);
            double length = double.Hypot(end.X - start.X, end.Y - start.Y);
            double endOffset = offset + length;

            // Leave the gap between visible edge segments clear where they meet at a vertex.
            while (nextParticle < offset) nextParticle += spacing;
            while (nextParticle <= endOffset && nextParticle <= travel)
            {
                double t = (nextParticle - offset) / length;
                yield return start + (end - start) * t;
                nextParticle += spacing;
            }

            offset = endOffset;
            previousEnd = end;
        }
    }

    private void DrawFlowParticles(DrawingContext context, EdgeGeometry g, bool reverse)
    {
        double length = Math.Sqrt(Math.Pow(g.End.X - g.Start.X, 2) + Math.Pow(g.End.Y - g.Start.Y, 2));
        if (length < 26) return;
        var core = new SolidColorBrush(Color.FromArgb(230, 236, 254, 255));
        for (int i = 0; i < 3; i++)
        {
            double t = ((_phase * 0.32 + i / 3.0) % 1.0);
            if (reverse) t = 1 - t;
            double px = g.Start.X + (g.End.X - g.Start.X) * t;
            double py = g.Start.Y + (g.End.Y - g.Start.Y) * t;
            context.DrawEllipse(core, null, new Point(px, py), 2.8, 2.8);
        }
    }

    private void DrawEdgeLabel(DrawingContext context, GraphEdge edge, EdgeGeometry g,
        bool isPath, bool isActive, bool isAccepted, bool isRejected, bool isBack, bool isSelected)
    {
        string? text = null;
        if (_visual is not null && _visual.EdgeLabels.TryGetValue(edge.Id, out var annotated))
            text = annotated;
        else if (_edgeLabelKind == EdgeLabelKind.Weight)
            text = edge.Weight.ToString("0.##");
        else if (_edgeLabelKind == EdgeLabelKind.Capacity)
            text = edge.Capacity.ToString("0.##");
        else if (_edgeLabelKind == EdgeLabelKind.CapacityFlow)
            text = $"{edge.Flow:0.##}/{edge.Capacity:0.##}";

        if (string.IsNullOrWhiteSpace(text)) return;

        Color textColor = TextMain;
        Color borderColor = Color.Parse("#68625B");
        if (isPath) { textColor = Color.Parse("#CBE8E1"); borderColor = PathColor; }
        else if (isActive) { textColor = Color.Parse("#FFCFBE"); borderColor = ActiveColor; }
        else if (isBack) { textColor = Color.Parse("#F6D4AC"); borderColor = FrontierColor; }
        else if (isRejected) { textColor = Color.Parse("#FFD1CE"); borderColor = RejectedColor; }
        else if (isSelected) { textColor = Color.Parse("#FFFFFF"); borderColor = Color.Parse("#F8FAFC"); }
        else if (isAccepted) { textColor = Color.Parse("#BDE4DA"); borderColor = AcceptedColor; }

        var ft = MakeText(text, _scale < 0.62 ? 11 : 12, new SolidColorBrush(textColor), UiTypeface, MonoTypeface);
        double chipW = ft.Width + 9;
        double chipH = ft.Height + 4;
        var center = g.LabelPosition ?? new Point((g.Start.X + g.End.X) / 2 - g.Nx * 13, (g.Start.Y + g.End.Y) / 2 - g.Ny * 13);
        var rect = new Rect(center.X - chipW / 2, center.Y - chipH / 2, chipW, chipH);
        var chipBrush = new SolidColorBrush(Color.FromArgb(242, 24, 23, 21));
        var chipPen = new Pen(new SolidColorBrush(Color.FromArgb(160, borderColor.R, borderColor.G, borderColor.B)), 1);
        context.DrawRectangle(chipBrush, chipPen, rect, chipH / 2, chipH / 2);
        context.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    private void DrawPendingEdge(DrawingContext context, IReadOnlyDictionary<Guid, GraphNode> nodes)
    {
        if (_pendingFrom is null || _model is null) return;
        if (!nodes.TryGetValue(_pendingFrom.Value, out var from)) return;
        var a = ToScreen(GetDisplayPosition(from));
        var b = _pointerScreen;
        var brush = new SolidColorBrush(ActiveColor);
        var pen = new Pen(brush, 2.2, new DashStyle(new double[] { 5, 4 }, _phase * 24 % 9), PenLineCap.Round);
        context.DrawLine(pen, a, b);
        context.DrawEllipse(brush, null, b, 4, 4);
        var ft = MakeText("выберите вторую вершину", 10, new SolidColorBrush(Color.FromArgb(220, 255, 243, 196)), UiRegular);
        var pos = new Point(b.X + 12, b.Y - 10);
        context.DrawText(ft, pos);
    }

    private void DrawNodes(DrawingContext context)
    {
        if (_model is null) return;
        double radius = ScreenRadius;
        foreach (var node in _model.Nodes)
        {
            var center = ToScreen(GetDisplayPosition(node));
            bool isActive = _visual?.ActiveNodes.Contains(node.Id) == true;
            bool isPath = _visual?.PathNodes.Contains(node.Id) == true;
            bool isVisited = _visual?.VisitedNodes.Contains(node.Id) == true;
            bool isFrontier = _visual?.FrontierNodes.Contains(node.Id) == true;
            bool isSelected = _selectedNode?.Id == node.Id;
            bool isHover = _hoverNode == node.Id;
            bool isPending = _pendingFrom == node.Id;

            if (isActive || isPending)
            {
                double progress = isActive && _previousVisual?.ActiveNodes.Contains(node.Id) != true
                    ? _highlightProgress : 1;
                double pulse = radius + 3 + 4 * progress;
                var pulseBrush = new SolidColorBrush(Color.FromArgb((byte)(150 * progress), ActiveColor.R, ActiveColor.G, ActiveColor.B));
                context.DrawEllipse(null, new Pen(pulseBrush, 1.8), center, pulse, pulse);
            }
            else if (isPath)
            {
                double progress = _previousVisual?.PathNodes.Contains(node.Id) == true ? 1 : _highlightProgress;
                var pathRing = new SolidColorBrush(Color.FromArgb((byte)(90 * progress), PathColor.R, PathColor.G, PathColor.B));
                context.DrawEllipse(null, new Pen(pathRing, 2), center, radius + 2 + 2 * progress, radius + 2 + 2 * progress);
            }

            var shadowBrush = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0));
            context.DrawEllipse(shadowBrush, null, new Point(center.X + 2, center.Y + 4), radius, radius);

            Color fill;
            Color border;
            if (isPath) { fill = Color.Parse("#31584E"); border = PathColor; }
            else if (isActive) { fill = Color.Parse("#CC785C"); border = ActiveColor; }
            else if (isFrontier) { fill = Color.Parse("#4B3826"); border = FrontierColor; }
            else if (isVisited) { fill = Color.Parse("#2C4741"); border = AcceptedColor; }
            else if (isHover) { fill = Color.Parse("#3A352F"); border = Color.Parse("#9B9082"); }
            else { fill = NodeFill; border = NodeBorder; }

            var fillBrush = new SolidColorBrush(fill);
            var borderBrush = new SolidColorBrush(border);
            var pen = new Pen(borderBrush, isSelected ? 2.8 : isPath || isActive ? 2.2 : 1.6);
            context.DrawEllipse(fillBrush, pen, center, radius, radius);

            if (isSelected)
            {
                var selPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 248, 250, 252)), 1.2, new DashStyle(new double[] { 3, 3 }, 0));
                context.DrawEllipse(null, selPen, center, radius + 5, radius + 5);
            }

            double fontSize = Math.Clamp(15 * _scale, 9.5, 16);
            if (node.Label.Length > 2)
                fontSize = Math.Max(8, Math.Min(fontSize, radius * 1.7 / (node.Label.Length * 0.62)));
            var labelColor = isActive && !isPath ? NodeFill : TextMain;
            var label = MakeText(node.Label, fontSize, new SolidColorBrush(labelColor), UiTypeface);
            context.DrawText(label, new Point(center.X - label.Width / 2, center.Y - label.Height / 2));

            if (_visual is not null && _visual.NodeTags.TryGetValue(node.Id, out var tag))
                DrawNodeTag(context, center, radius, tag);

            if (_visual is not null && _visual.NodeBadges.TryGetValue(node.Id, out var badge) && !string.IsNullOrWhiteSpace(badge))
                DrawNodeBadge(context, center, radius, badge, border, isActive || isPath);
        }
    }

    private void DrawNodeTag(DrawingContext context, Point center, double radius, string tag)
    {
        Color color = tag == "S" ? AcceptedColor : tag == "T" ? RejectedColor : FrontierColor;
        var ft = MakeText(tag, 9.5, new SolidColorBrush(Color.FromArgb(255, 6, 15, 26)), UiTypeface);
        double w = Math.Max(17, ft.Width + 9);
        double h = 17;
        var rect = new Rect(center.X - w / 2, center.Y - radius - h - 7, w, h);
        var brush = new SolidColorBrush(Color.FromArgb(235, color.R, color.G, color.B));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(255, 220, 255, 245)), 1);
        context.DrawRectangle(brush, pen, rect, h / 2, h / 2);
        context.DrawText(ft, new Point(rect.Center.X - ft.Width / 2, rect.Center.Y - ft.Height / 2));
    }

    private void DrawNodeBadge(DrawingContext context, Point center, double radius, string badge, Color borderColor, bool strong)
    {
        bool isInfinity = badge.Contains('∞');
        double fontSize = isInfinity ? 15 : 9;
        double h = isInfinity ? 23 : 17;
        var ft = MakeText(badge, fontSize, new SolidColorBrush(strong ? Color.Parse("#FAF9F5") : TextMuted), MonoTypeface);
        double w = ft.Width + (isInfinity ? 14 : 10);
        var rect = new Rect(center.X - w / 2, center.Y + radius + 8, w, h);
        var brush = new SolidColorBrush(Color.FromArgb(235, 24, 23, 21));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(strong ? (byte)220 : (byte)120, borderColor.R, borderColor.G, borderColor.B)), 1);
        context.DrawRectangle(brush, pen, rect, h / 2, h / 2);
        context.DrawText(ft, new Point(rect.Center.X - ft.Width / 2, rect.Center.Y - ft.Height / 2));
    }

    private GraphNode? HitNode(Point screen)
    {
        if (_model is null) return null;
        double radius = ScreenRadius + 4;
        for (int i = _model.Nodes.Count - 1; i >= 0; i--)
        {
            var node = _model.Nodes[i];
            var center = ToScreen(GetDisplayPosition(node));
            double dx = screen.X - center.X;
            double dy = screen.Y - center.Y;
            if (dx * dx + dy * dy <= radius * radius) return node;
        }
        return null;
    }

    private GraphEdge? HitEdge(Point screen)
    {
        if (_model is null) return null;
        var nodes = _model.Nodes.ToDictionary(n => n.Id);
        GraphEdge? best = null;
        double bestDistance = 12;
        foreach (var edge in _model.Edges)
        {
            var g = GetEdgeGeometry(edge, nodes);
            if (g is null) continue;
            if (g.Value.Curve is { } curve)
            {
                if (curve.StrokeContains(new Pen(Brushes.Black, 14), screen)
                    || g.Value.LabelPosition is { } label && new Rect(label.X - 9, label.Y - 9, 18, 18).Contains(screen))
                    return edge;
                continue;
            }

            double distance = DistanceToSegment(screen, g.Value.Start, g.Value.End);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = edge;
            }
        }
        return best;
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lengthSquared = dx * dx + dy * dy;
        if (lengthSquared < 1e-6) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared;
        t = Math.Clamp(t, 0, 1);
        double px = a.X + t * dx;
        double py = a.Y + t * dy;
        return Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
    }

    private static FormattedText MakeText(string text, double size, IBrush brush, params Typeface[] typefaces)
    {
        var typeface = typefaces.Length > 0 ? typefaces[0] : UiRegular;
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush);
    }

    private readonly record struct EdgeGeometry(
        Point Start,
        Point End,
        double Nx,
        double Ny,
        double Ux,
        double Uy,
        StreamGeometry? Curve = null,
        Point? LabelPosition = null);
}
