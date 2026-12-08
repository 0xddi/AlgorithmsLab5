using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using GraphLab.Models;

namespace GraphLab.Controls;

public enum MatrixKind
{
    Adjacency,
    Incidence
}

public partial class MatrixEditor : UserControl
{
    private GraphModel? _model;
    private MatrixKind _kind = MatrixKind.Adjacency;
    private bool _building;

    public MatrixEditor()
    {
        InitializeComponent();

        AdjacencyModeButton.Click += (_, _) => SetKind(MatrixKind.Adjacency);
        IncidenceModeButton.Click += (_, _) => SetKind(MatrixKind.Incidence);
        MatrixScroll.AddHandler(PointerWheelChangedEvent, ScrollMatrix, RoutingStrategies.Tunnel);
    }

    public event Action<string>? GraphEdited;
    public event Action<MatrixKind>? KindChanged;

    public MatrixKind Kind => _kind;

    public void SetModel(GraphModel? model)
    {
        _model = model;
        BuildMatrix();
    }

    public void Refresh() => BuildMatrix();

    private void SetKind(MatrixKind kind)
    {
        AdjacencyModeButton.IsChecked = kind == MatrixKind.Adjacency;
        IncidenceModeButton.IsChecked = kind == MatrixKind.Incidence;
        if (_kind == kind) return;
        var previousKind = _kind;
        _kind = kind;
        MatrixScroll.Offset = default;
        BuildMatrix();
        KindChanged?.Invoke(previousKind);
    }

    private void ScrollMatrix(object? sender, PointerWheelEventArgs e)
    {
        var offset = MatrixScroll.Offset;
        var limit = MatrixScroll.ScrollBarMaximum;
        bool horizontal = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0 || limit.Y <= 0;
        const double wheelStep = 48;
        var next = horizontal
            ? offset.WithX(Math.Clamp(offset.X - (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) * wheelStep, 0, limit.X))
            : offset.WithY(Math.Clamp(offset.Y - e.Delta.Y * wheelStep, 0, limit.Y));
        MatrixScroll.Offset = next;
        e.Handled = true;
    }

    private void BuildMatrix()
    {
        if (MatrixGrid is null) return;
        _building = true;
        try
        {
            MatrixGrid.Children.Clear();
            MatrixGrid.ColumnDefinitions.Clear();
            MatrixGrid.RowDefinitions.Clear();

            var model = _model;
            if (model is null || model.Nodes.Count == 0)
            {
                MatrixScroll.IsVisible = false;
                EmptyText.IsVisible = true;
                EmptyText.Text = "Добавьте вершины, чтобы увидеть матрицу.";
                SizeText.Text = "0 × 0";
                KindHint.Text = "Матрица строится по текущему графу.";
                FooterHint.Text = "Изменения в матрице сразу синхронизируются с холстом.";
                return;
            }

            EmptyText.IsVisible = false;
            MatrixScroll.IsVisible = true;

            if (_kind == MatrixKind.Adjacency)
                BuildAdjacency(model);
            else
                BuildIncidence(model);
        }
        finally
        {
            _building = false;
        }
    }

    private void BuildAdjacency(GraphModel model)
    {
        int n = model.Nodes.Count;
        const double rowHeaderWidth = 34;
        const double cellWidth = 38;
        const double headerHeight = 28;
        const double rowHeight = 32;

        MatrixGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rowHeaderWidth) });
        for (int i = 0; i < n; i++)
            MatrixGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cellWidth) });
        MatrixGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(headerHeight) });
        for (int i = 0; i < n; i++)
            MatrixGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowHeight) });

        var corner = new Border
        {
            Classes = { "matrixCorner" },
            Child = new TextBlock
            {
                Text = "A\\B",
                Classes = { "tiny" },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        ToolTip.SetTip(corner, "Строка - начало ребра, столбец - конец");
        AddToGrid(corner, 0, 0);

        for (int i = 0; i < n; i++)
        {
            var top = HeaderCell(model.Nodes[i].Label, $"Вершина {model.Nodes[i].Label}");
            AddToGrid(top, i + 1, 0);
            var left = HeaderCell(model.Nodes[i].Label, $"Вершина {model.Nodes[i].Label}");
            AddToGrid(left, 0, i + 1);
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                var from = model.Nodes[i];
                var to = model.Nodes[j];
                var edge = FindAdjacencyEdge(model, from.Id, to.Id);
                double value = edge?.Weight ?? 0;
                var display = new TextBlock
                {
                    Text = value > 0 ? value.ToString("0.##", CultureInfo.InvariantCulture) : "0",
                    Classes = { "matrixCellText" }
                };
                var cell = new Border
                {
                    Classes = { "matrixCell" },
                    Child = display
                };
                if (value > 0) cell.Classes.Add("hasValue");
                if (i == j)
                {
                    cell.Classes.Add("diagonal");
                    if (value > 0) cell.Classes.Add("isLoop");
                }

                string relation = model.Directed
                    ? $"{from.Label} → {to.Label}"
                    : $"{from.Label} - {to.Label}";
                ToolTip.SetTip(cell, value > 0
                    ? $"{relation}: вес {value:0.##}. Двойной клик - изменить."
                    : $"{relation}: связи нет. Двойной клик - добавить/изменить вес.");

                var modelRef = model;
                var fromId = from.Id;
                var toId = to.Id;
                double oldValue = value;
                cell.DoubleTapped += (_, e) =>
                {
                    BeginAdjacencyEdit(cell, display, modelRef, fromId, toId, oldValue);
                    e.Handled = true;
                };

                AddToGrid(cell, j + 1, i + 1);
            }
        }

        SizeText.Text = $"{n} × {n}";
        KindHint.Text = model.Directed
            ? "Строка - начало дуги, столбец - конец. Двойной клик по ячейке задаёт вес, 0 удаляет связь. Диагональ - петли."
            : "Строки и столбцы - вершины. Двойной клик по ячейке задаёт вес, 0 удаляет связь. Диагональ - петли.";
        FooterHint.Text = "Изменения сразу отражаются на холсте и сбрасывают построенный обход.";
        FooterHint.Classes.Set("noticeError", false);
    }

    private void BuildIncidence(GraphModel model)
    {
        int n = model.Nodes.Count;
        int edgeCount = model.Edges.Count;
        const double rowHeaderWidth = 34;
        const double columnWidth = 76;
        const double headerHeight = 34;
        const double rowHeight = 38;

        if (edgeCount == 0)
        {
            MatrixScroll.IsVisible = false;
            EmptyText.IsVisible = true;
            EmptyText.Text = "В графе пока нет рёбер. Добавьте их на холсте или в матрице смежности.";
            SizeText.Text = $"{n} × 0";
            KindHint.Text = "Столбцы матрицы инцидентности соответствуют рёбрам графа.";
            FooterHint.Text = "После добавления рёбер здесь появится матрица.";
            return;
        }

        MatrixGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rowHeaderWidth) });
        for (int i = 0; i < edgeCount; i++)
            MatrixGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columnWidth) });
        MatrixGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(headerHeight) });
        for (int i = 0; i < n; i++)
            MatrixGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowHeight) });

        var corner = new Border
        {
            Classes = { "matrixCorner" },
            Child = new TextBlock
            {
                Text = "V\\E",
                Classes = { "tiny" },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        ToolTip.SetTip(corner, "Строка - вершина, столбец - ребро");
        AddToGrid(corner, 0, 0);

        for (int i = 0; i < n; i++)
        {
            var header = HeaderCell(model.Nodes[i].Label, $"Вершина {model.Nodes[i].Label}");
            AddToGrid(header, 0, i + 1);
        }

        for (int e = 0; e < edgeCount; e++)
        {
            var edge = model.Edges[e];
            var header = IncidenceHeader(model, edge, e);
            AddToGrid(header, e + 1, 0);
        }

        int[] values = model.Directed ? new[] { -1, 0, 1, 2 } : new[] { 0, 1, 2 };
        string[] options = model.Directed ? new[] { "−1", "0", "+1", "2" } : new[] { "0", "1", "2" };

        for (int i = 0; i < n; i++)
        {
            var vertex = model.Nodes[i];
            for (int e = 0; e < edgeCount; e++)
            {
                var edge = model.Edges[e];
                int current = GraphIO.IncidenceValue(edge, vertex.Id, model.Directed);
                int selectedIndex = Array.IndexOf(values, current);
                if (selectedIndex < 0) selectedIndex = Array.IndexOf(values, 0);

                var combo = new ComboBox
                {
                    Classes = { "matrixCombo" },
                    ItemsSource = options,
                    SelectedIndex = selectedIndex,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTip.SetTip(combo, $"{vertex.Label} / {EdgeName(model, edge)}: выберите значение");

                var localValues = values;
                var modelRef = model;
                var vertexRef = vertex;
                var edgeRef = edge;
                combo.SelectionChanged += (_, _) =>
                {
                    if (_building || combo.SelectedIndex < 0) return;
                    int newValue = localValues[combo.SelectedIndex];
                    int oldValue = GraphIO.IncidenceValue(edgeRef, vertexRef.Id, modelRef.Directed);
                    if (newValue == oldValue) return;

                    if (!ApplyIncidenceChange(modelRef, edgeRef, vertexRef, newValue, out string message))
                    {
                        ShowFooterError(message);
                        _building = true;
                        combo.SelectedIndex = Array.IndexOf(localValues, oldValue);
                        _building = false;
                        return;
                    }

                    FooterHint.Text = message;
                    FooterHint.Classes.Set("noticeError", false);
                    NotifyEdited(message);
                };

                AddToGrid(combo, e + 1, i + 1);
            }
        }

        SizeText.Text = $"{n} × {edgeCount}";
        KindHint.Text = model.Directed
            ? "Столбцы - рёбра. −1 - начало дуги, +1 - конец, 2 - петля, 0 - нет инцидентности; 0 у конца удаляет ребро."
            : "Столбцы - рёбра. 1 - вершина инцидентна ребру (второй конец может замениться), 2 - петля, 0 у конца удаляет ребро.";
        FooterHint.Text = "Выберите значение в ячейке, чтобы изменить ребро на холсте.";
        FooterHint.Classes.Set("noticeError", false);
    }

    private Border HeaderCell(string text, string tooltip)
    {
        var border = new Border
        {
            Classes = { "matrixHeader" },
            Child = new TextBlock { Text = text, Classes = { "matrixHeaderText" } }
        };
        ToolTip.SetTip(border, tooltip);
        return border;
    }

    private Border IncidenceHeader(GraphModel model, GraphEdge edge, int index)
    {
        string from = model.FindNode(edge.From)?.Label ?? "?";
        string to = model.FindNode(edge.To)?.Label ?? "?";
        string label = edge.From == edge.To
            ? $"{from}↺"
            : model.Directed ? $"{from}→{to}" : $"{from}-{to}";
        var panel = new StackPanel
        {
            Spacing = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = label,
                    Classes = { "matrixHeaderText" },
                    FontSize = 10.5
                },
                new TextBlock
                {
                    Text = edge.Weight.ToString("0.##", CultureInfo.InvariantCulture),
                    Classes = { "tiny" },
                    FontSize = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            }
        };
        var border = new Border { Classes = { "matrixHeader" }, Child = panel };
        ToolTip.SetTip(border, $"Ребро e{index + 1}: {label}, вес {edge.Weight:0.##}");
        return border;
    }

    private void AddToGrid(Control control, int column, int row)
    {
        Grid.SetColumn(control, column);
        Grid.SetRow(control, row);
        MatrixGrid.Children.Add(control);
    }

    private static GraphEdge? FindAdjacencyEdge(GraphModel model, Guid a, Guid b)
    {
        return model.Directed
            ? model.Edges.FirstOrDefault(e => e.From == a && e.To == b)
            : model.Edges.FirstOrDefault(e =>
                (e.From == a && e.To == b) || (e.From == b && e.To == a));
    }

    private static string EdgeName(GraphModel model, GraphEdge edge)
    {
        string from = model.FindNode(edge.From)?.Label ?? "?";
        string to = model.FindNode(edge.To)?.Label ?? "?";
        if (edge.From == edge.To) return $"{from}↺";
        return model.Directed ? $"{from}→{to}" : $"{from}-{to}";
    }

    private void BeginAdjacencyEdit(Border cell, TextBlock display, GraphModel model,
        Guid fromId, Guid toId, double oldValue)
    {
        if (cell.Child is TextBox) return;

        var editor = new TextBox
        {
            Text = oldValue > 0 ? oldValue.ToString("0.##", CultureInfo.InvariantCulture) : "",
            PlaceholderText = "0",
            Classes = { "matrixCellEditor" }
        };
        cell.Child = editor;
        bool finished = false;

        void Restore()
        {
            if (ReferenceEquals(cell.Child, editor)) cell.Child = display;
        }

        bool Commit(bool fromLostFocus)
        {
            if (finished) return true;
            string raw = editor.Text?.Trim() ?? "";
            if (raw.Length == 0) raw = "0";
            if (!double.TryParse(raw.Replace(',', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value) || value < 0 || value > 99999)
            {
                ShowFooterError("Введите неотрицательное число не больше 99999.");
                if (fromLostFocus)
                {
                    finished = true;
                    Restore();
                }
                return false;
            }

            finished = true;
            Restore();

            string from = model.FindNode(fromId)?.Label ?? "?";
            string to = model.FindNode(toId)?.Label ?? "?";
            string relation = model.Directed ? $"{from} → {to}" : $"{from} - {to}";
            var edge = FindAdjacencyEdge(model, fromId, toId);

            if (value <= 0)
            {
                if (edge is not null)
                {
                    model.RemoveEdge(edge.Id);
                    display.Text = "0";
                    NotifyEdited($"Связь {relation} удалена");
                }
                else
                {
                    display.Text = "0";
                }
                return true;
            }

            if (edge is not null)
            {
                if (Math.Abs(edge.Weight - value) < 0.0001)
                {
                    display.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
                    return true;
                }
                model.SetValue(edge, GraphValueKind.Weight, value);
                display.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
                NotifyEdited($"Вес связи {relation}: {value:0.##}");
            }
            else
            {
                var created = model.AddEdge(fromId, toId, value, GraphValueKind.Weight);
                if (created is null)
                {
                    ShowFooterError("Не удалось создать связь: возможно, она уже существует.");
                    display.Text = "0";
                    return true;
                }
                display.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
                NotifyEdited($"Создана связь {relation} с весом {value:0.##}");
            }
            return true;
        }

        editor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                if (Commit(false)) e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                finished = true;
                Restore();
                e.Handled = true;
            }
        };
        editor.LostFocus += (_, _) =>
        {
            if (!finished) Commit(true);
        };

        Dispatcher.UIThread.Post(() =>
        {
            editor.Focus();
            editor.SelectAll();
        }, DispatcherPriority.Input);
    }

    private static bool ApplyIncidenceChange(GraphModel model, GraphEdge edge, GraphNode vertex,
        int newValue, out string message)
    {
        message = "";
        bool directed = model.Directed;
        bool isLoop = edge.From == edge.To;
        string vertexLabel = vertex.Label;
        string edgeLabel = EdgeName(model, edge);

        bool Duplicate(Guid from, Guid to)
        {
            return model.Edges.Any(e => e.Id != edge.Id && (directed
                ? e.From == from && e.To == to
                : (e.From == from && e.To == to) || (e.From == to && e.To == from)));
        }

        if (newValue == 2)
        {
            if (isLoop && edge.From == vertex.Id) return true;
            if (Duplicate(vertex.Id, vertex.Id))
            {
                message = $"Петля у вершины {vertexLabel} уже существует.";
                return false;
            }
            edge.From = vertex.Id;
            edge.To = vertex.Id;
            message = $"Ребро {edgeLabel} превращено в петлю у вершины {vertexLabel}.";
            return true;
        }

        if (isLoop)
        {
            if (newValue == 0)
            {
                model.RemoveEdge(edge.Id);
                message = $"Петля {edgeLabel} удалена.";
                return true;
            }

            if (vertex.Id == edge.From)
            {
                message = "Петля задаётся значением 2. Выберите другую вершину, чтобы получить обычное ребро.";
                return false;
            }

            Guid other = vertex.Id;
            Guid loopVertex = edge.From;
            if (directed)
            {
                if (newValue == -1)
                {
                    if (Duplicate(other, loopVertex))
                    {
                        message = "Такое ребро уже существует.";
                        return false;
                    }
                    edge.From = other;
                    edge.To = loopVertex;
                    message = $"Петля превращена в дугу {EdgeName(model, edge)}.";
                    return true;
                }
                if (newValue == 1)
                {
                    if (Duplicate(loopVertex, other))
                    {
                        message = "Такое ребро уже существует.";
                        return false;
                    }
                    edge.From = loopVertex;
                    edge.To = other;
                    message = $"Петля превращена в дугу {EdgeName(model, edge)}.";
                    return true;
                }
            }
            else if (newValue == 1)
            {
                if (Duplicate(loopVertex, other))
                {
                    message = "Такое ребро уже существует.";
                    return false;
                }
                edge.From = loopVertex;
                edge.To = other;
                message = $"Петля превращена в ребро {EdgeName(model, edge)}.";
                return true;
            }

            message = "Недопустимое значение для петли.";
            return false;
        }

        if (newValue == 0)
        {
            if (vertex.Id == edge.From || vertex.Id == edge.To)
            {
                model.RemoveEdge(edge.Id);
                message = $"Ребро {edgeLabel} удалено (у ребра должны остаться две вершины).";
                return true;
            }
            message = "Эта вершина не инцидентна ребру.";
            return false;
        }

        if (directed)
        {
            if (newValue == -1)
            {
                if (vertex.Id == edge.To)
                {
                    message = "Начало и конец должны различаться. Для петли выберите значение 2.";
                    return false;
                }
                if (Duplicate(vertex.Id, edge.To))
                {
                    message = "Такая дуга уже существует.";
                    return false;
                }
                edge.From = vertex.Id;
                message = $"Начало ребра {edgeLabel} изменено на {vertexLabel}.";
                return true;
            }
            if (newValue == 1)
            {
                if (vertex.Id == edge.From)
                {
                    message = "Начало и конец должны различаться. Для петли выберите значение 2.";
                    return false;
                }
                if (Duplicate(edge.From, vertex.Id))
                {
                    message = "Такая дуга уже существует.";
                    return false;
                }
                edge.To = vertex.Id;
                message = $"Конец ребра {edgeLabel} изменён на {vertexLabel}.";
                return true;
            }
        }
        else if (newValue == 1)
        {
            if (vertex.Id == edge.From || vertex.Id == edge.To) return true;
            if (Duplicate(edge.From, vertex.Id))
            {
                message = "Такое ребро уже существует.";
                return false;
            }
            edge.To = vertex.Id;
            message = $"Ребро {edgeLabel} теперь соединяет {model.FindNode(edge.From)?.Label} и {vertexLabel}.";
            return true;
        }

        message = "Недопустимое значение для матрицы инцидентности.";
        return false;
    }

    private void NotifyEdited(string message)
    {
        _model?.NotifyChanged();
        Dispatcher.UIThread.Post(() => GraphEdited?.Invoke(message), DispatcherPriority.Background);
    }

    private void ShowFooterError(string message)
    {
        FooterHint.Text = message;
        FooterHint.Classes.Set("noticeError", true);
    }
}
