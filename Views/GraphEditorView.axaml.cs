using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GraphLab.Algorithms;
using GraphLab.Controls;
using GraphLab.Models;
using GraphLab.Playback;

namespace GraphLab.Views;

public partial class GraphEditorView : UserControl
{
    private readonly PlaybackEngine _engine;
    private readonly Dictionary<MatrixKind, string> _csvDrafts = new();
    private TraversalResult? _result;
    private bool _ready;
    private bool _refreshingSelectors;

    public GraphEditorView()
    {
        InitializeComponent();

        _engine = new PlaybackEngine(ApplyStep);
        _engine.Changed += OnPlaybackChanged;
        Playback.Attach(_engine);

        Toolbar.Attach(GraphCanvas, GraphValueKind.Weight, showDirected: true);
        Inspector.Attach(GraphCanvas, GraphValueKind.Weight);
        MatrixView.GraphEdited += OnMatrixEdited;
        MatrixView.KindChanged += previousKind =>
        {
            _csvDrafts[previousKind] = MatrixBox.Text ?? "";
            UpdateMatrixCsv();
        };

        GraphCanvas.GraphEdited += OnGraphEdited;
        GraphCanvas.StatusMessage += message => CanvasHint.Text = message;

        Toolbar.SampleRequested += (_, _) => LoadSample();
        Toolbar.ClearRequested += (_, _) => ClearGraph();

        BuildButton.Click += (_, _) => BuildSteps();
        AlgorithmBox.SelectionChanged += (_, _) => AutoRebuild();
        NeighborOrderBox.SelectionChanged += (_, _) => AutoRebuild();
        StartBox.SelectionChanged += (_, _) => AutoRebuild();

        ApplyMatrixButton.Click += (_, _) => ApplyMatrix();
        OpenGraphButton.Click += async (_, _) => await OpenGraphAsync();
        SaveGraphButton.Click += async (_, _) => await SaveGraphAsync();
        ImportCsvButton.Click += ImportCsv_Click;
        ExportCsvButton.Click += ExportCsv_Click;

        LoadSample();
        _ready = true;
        BuildSteps();
    }

    private void AutoRebuild()
    {
        if (_ready && !_refreshingSelectors) BuildSteps();
    }

    private void LoadSample()
    {
        SetGraph(Samples.TraversalGraph(), autoBuild: false,
            "Загружен демонстрационный граф из 8 вершин. Выберите стартовую вершину и алгоритм, затем запустите демонстрацию.");
        BuildSteps();
    }

    private void ClearGraph()
    {
        bool directed = GraphCanvas.Model?.Directed == true;
        SetGraph(new GraphModel { Directed = directed }, autoBuild: false,
            "Граф очищен. Добавьте вершины и рёбра вручную или нажмите «Пример».");
    }

    private void SetGraph(GraphModel model, bool autoBuild, string message)
    {
        GraphCanvas.Model = model;
        Toolbar.RefreshModelState();
        GraphCanvas.ClearVisual();
        _result = null;
        _engine.Clear();
        RefreshSelectors();
        UpdateMatrix();
        CanvasHint.Text = message;
        Journal.SetMessage("ℹ " + message);
        NoticeText.IsVisible = false;
        if (autoBuild) BuildSteps();
    }

    private void RefreshSelectors()
    {
        _refreshingSelectors = true;
        try
        {
            var model = GraphCanvas.Model;
            var previous = (StartBox.SelectedItem as NodeOption)?.Id;
            var options = model?.Nodes
                .Select(n => new NodeOption { Id = n.Id, Label = n.Label })
                .ToList() ?? new List<NodeOption>();
            StartBox.ItemsSource = options;
            StartBox.SelectedItem = options.FirstOrDefault(x => x.Id == previous) ?? options.FirstOrDefault();
        }
        finally
        {
            _refreshingSelectors = false;
        }
    }

    private void UpdateMatrix()
    {
        _csvDrafts.Clear();
        if (GraphCanvas.Model is { } model)
        {
            GraphSummary.Text = $"Вершины: {model.Nodes.Count} · Рёбра: {model.Edges.Count}";
            MatrixView.SetModel(model);
        }
        else
        {
            MatrixView.SetModel(null);
        }
        UpdateMatrixCsv();
    }

    private bool IsIncidenceMode => MatrixView.Kind == MatrixKind.Incidence;

    private string MatrixName => IsIncidenceMode ? "матрицы инцидентности" : "матрицы смежности";

    private void UpdateMatrixCsv()
    {
        CsvEditor.Header = $"CSV-редактор {MatrixName}";
        MatrixBox.PlaceholderText = $"CSV {MatrixName}";
        Avalonia.Automation.AutomationProperties.SetName(MatrixBox, $"CSV {MatrixName}");
        ToolTip.SetTip(MatrixBox, IsIncidenceMode
            ? @"Начните с V\E. В первой строке перечислите рёбра. Например, e1:5 задаёт ребро весом 5. Если вес опущен, используется 1."
            : null);
        MatrixBox.Text = _csvDrafts.GetValueOrDefault(MatrixView.Kind) ??
            (GraphCanvas.Model is { } model
                ? IsIncidenceMode ? GraphIO.BuildIncidenceCsv(model) : GraphIO.BuildAdjacencyCsv(model)
                : "");
    }

    private void OnMatrixEdited(string message)
    {
        GraphCanvas.MarkUnsaved();
        OnGraphEdited(message);
        ShowNotice(message);
    }

    private void BuildSteps()
    {
        var model = GraphCanvas.Model;
        if (model is null || model.Nodes.Count == 0)
        {
            _engine.Clear();
            GraphCanvas.ClearVisual();
            StepDescription.Text = "Добавьте хотя бы одну вершину или загрузите пример.";
            Journal.SetMessage("Добавьте вершины и рёбра на холсте или загрузите пример.");
            CanvasHint.Text = "Граф пуст.";
            return;
        }

        if (StartBox.SelectedItem is not NodeOption option || model.FindNode(option.Id) is null)
        {
            var first = model.Nodes[0];
            option = new NodeOption { Id = first.Id, Label = first.Label };
            _refreshingSelectors = true;
            StartBox.ItemsSource = model.Nodes.Select(n => new NodeOption { Id = n.Id, Label = n.Label }).ToList();
            StartBox.SelectedItem = option;
            _refreshingSelectors = false;
        }

        var kind = AlgorithmBox.SelectedIndex == 1 ? TraversalKind.Dfs : TraversalKind.Bfs;
        AlgorithmSubtitle.Text = kind == TraversalKind.Dfs ? "Обход в глубину · DFS" : "Обход в ширину · BFS";
        var order = NeighborOrderBox.SelectedIndex == 1 ? NeighborOrder.ByWeight : NeighborOrder.ByLabel;
        _result = TraversalAlgorithms.Build(model, option.Id, kind, order);
        if (_result.Steps.Count == 0)
        {
            Journal.SetMessage("Не удалось построить обход: проверьте выбранную вершину.");
            return;
        }

        _engine.Load(_result.Steps);
        CanvasHint.Text = "Нажмите «Пуск» для автоматической демонстрации или «▶» для пошагового просмотра.";
        NoticeText.IsVisible = false;
    }

    private void ApplyStep(int index)
    {
        var step = _engine.Steps[index];
        GraphCanvas.SetVisual(step.Visual);
        StepNumber.Text = $"Шаг {index + 1} из {_engine.Steps.Count}";
        CurrentStepTitle.Text = step.Title;
        StepDescription.Text = step.Description;
        TraversalState.IsVisible = true;
        RecentEmpty.IsVisible = false;

        var previousFrontier = index > 0 ? _engine.Steps[index - 1].Visual.FrontierNodes : null;
        var isDepthFirst = AlgorithmBox.SelectedIndex == 1;
        var frontierEntries = (step.TraversalFrontier ?? Array.Empty<Guid>()).Select((id, position) =>
        {
            bool isNew = previousFrontier?.Contains(id) != true;
            string caption = position == 0 ? (isDepthFirst ? "вершина стека" : "следующая") : "";
            if (isNew) caption = caption.Length > 0 ? caption + " · добавлена" : "добавлена";
            return new FrontierEntry(NodeLabel(id), caption, position == 0, isNew);
        }).ToArray();
        FrontierView.SetState(frontierEntries, isDepthFirst, animate: true);
        VisitedOrder.Text = step.Visual.VisitedNodes.Count == 0
            ? "-"
            : string.Join(" → ", _result!.Order.Where(step.Visual.VisitedNodes.Contains).Select(NodeLabel));
        RecentSteps.ItemsSource = Enumerable.Range(Math.Max(0, index - 2), Math.Min(3, index + 1))
            .Select(i => new RecentStep($"{i + 1:00}", _engine.Steps[i].Title, i == index))
            .ToArray();

        var entries = new List<string>();
        for (int i = 0; i <= index; i++)
        {
            var current = _engine.Steps[i];
            entries.Add($"{(i == index ? "▶" : "·")} Шаг {i + 1:00} · {current.Title}\n{current.Description}");
        }
        Journal.SetEntries(entries);

        CanvasHint.Text = step.Metrics;
    }

    private string NodeLabel(Guid id) => GraphCanvas.Model?.FindNode(id)?.Label ?? "-";

    private void OnPlaybackChanged()
    {
        if (_engine.HasSteps) return;
        StepNumber.Text = "";
        CurrentStepTitle.Text = "Постройте обход";
        StepDescription.Text = "Выберите алгоритм и стартовую вершину, затем постройте обход.";
        TraversalState.IsVisible = false;
        FrontierView.Clear();
        RecentSteps.ItemsSource = null;
        RecentEmpty.IsVisible = true;
    }

    private sealed record RecentStep(string Number, string Title, bool IsCurrent);

    private void OnGraphEdited(string message)
    {
        _result = null;
        _engine.Clear();
        GraphCanvas.ClearVisual();
        RefreshSelectors();
        UpdateMatrix();
        CanvasHint.Text = message + " · Постройте обход заново.";
        Journal.SetMessage($"✎ {message}. Постройте обход заново, чтобы увидеть актуальные шаги.");
        NoticeText.IsVisible = false;
    }

    private async Task SaveGraphAsync()
    {
        var model = GraphCanvas.Model;
        if (model is null || model.Nodes.Count == 0)
        {
            ShowNotice("Нечего сохранять: граф пуст.", true);
            return;
        }
        try
        {
            long revision = GraphCanvas.EditRevision;
            bool saved = await GraphIO.SaveGraphAsync(this, model, "Сохранить граф", "graph.json");
            if (saved)
            {
                GraphCanvas.MarkSaved(revision);
                ShowNotice("Граф сохранён в JSON-файл.");
            }
        }
        catch (Exception ex)
        {
            ShowNotice("Ошибка сохранения: " + ex.Message, true);
        }
    }

    private async Task OpenGraphAsync()
    {
        try
        {
            var model = await GraphIO.LoadGraphAsync(this, "Загрузить граф");
            if (model is null) return;
            SetGraph(model, autoBuild: true, $"Граф загружен: {model.Nodes.Count} вершин, {model.Edges.Count} рёбер.");
            ShowNotice("Граф успешно загружен.");
        }
        catch (Exception ex)
        {
            ShowNotice("Ошибка загрузки: " + ex.Message, true);
        }
    }

    private void ApplyMatrix()
    {
        if (GraphCanvas.Model is not { } current) return;
        try
        {
            string csv = MatrixBox.Text ?? "";
            var model = IsIncidenceMode
                ? GraphIO.ParseIncidenceCsv(csv, current.Directed, current)
                : GraphIO.ParseAdjacencyCsv(csv, current.Directed, current);
            SetGraph(model, autoBuild: true,
                $"Матрица применена: {model.Nodes.Count} вершин, {model.Edges.Count} рёбер.");
            GraphCanvas.MarkUnsaved();
            ShowNotice("Матрица успешно применена к графу.");
        }
        catch (Exception ex)
        {
            ShowNotice("Ошибка матрицы: " + ex.Message, true);
            Journal.SetMessage("✕ Не удалось применить матрицу.\n" + ex.Message);
        }
    }

    private async void ImportCsv_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var text = await GraphIO.LoadTextAsync(this, $"Импорт {MatrixName}", "csv");
            if (text is null) return;
            MatrixBox.Text = text;
            ApplyMatrix();
        }
        catch (Exception ex)
        {
            ShowNotice("Ошибка импорта CSV: " + ex.Message, true);
        }
    }

    private async void ExportCsv_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            bool saved = await GraphIO.SaveTextAsync(this, $"Экспорт {MatrixName}",
                IsIncidenceMode ? "incidence.csv" : "adjacency.csv", "csv", MatrixBox.Text ?? "");
            if (saved) ShowNotice("Матрица сохранена в CSV-файл.");
        }
        catch (Exception ex)
        {
            ShowNotice("Ошибка экспорта CSV: " + ex.Message, true);
        }
    }

    private void ShowNotice(string message, bool error = false)
    {
        NoticeText.Text = message;
        NoticeText.Classes.Set("noticeError", error);
        NoticeText.Classes.Set("noticeSuccess", !error);
        NoticeText.IsVisible = true;
    }
}
