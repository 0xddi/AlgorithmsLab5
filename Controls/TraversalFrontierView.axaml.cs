using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace GraphLab.Controls;

public sealed record FrontierEntry(string Label, string Caption, bool IsFirst, bool IsNew)
{
    public bool HasCaption => !string.IsNullOrWhiteSpace(Caption);
}

public partial class TraversalFrontierView : UserControl
{
    public TraversalFrontierView()
    {
        InitializeComponent();
    }

    public void SetState(IReadOnlyList<FrontierEntry> entries, bool isStack, bool animate)
    {
        bool empty = entries.Count == 0;
        TitleText.Text = isStack ? "Стек DFS" : "Очередь BFS";
        CountText.Text = VertexCount(entries.Count);
        OrderText.Text = isStack ? "верх → дно" : "голова → хвост";
        FlowText.Text = isStack
            ? "Новые вершины кладутся наверх. Следующей извлекается верхняя карточка."
            : "Новые вершины встают в хвост. Следующей извлекается карточка у головы очереди.";
        EmptyTitle.Text = isStack ? "Стек пуст" : "Очередь пуста";
        EmptyHint.Text = isStack
            ? "Все достижимые из старта вершины уже обработаны."
            : "Новые вершины появятся здесь, когда их добавят в очередь.";

        QueueItems.Children.Clear();
        StackItems.Children.Clear();
        QueueView.IsVisible = !isStack && !empty;
        StackView.IsVisible = isStack && !empty;
        EmptyView.IsVisible = empty;
        if (empty) return;

        if (isStack) BuildStack(entries, animate);
        else BuildQueue(entries, animate);
    }

    public void Clear()
    {
        QueueItems.Children.Clear();
        StackItems.Children.Clear();
        QueueView.IsVisible = false;
        StackView.IsVisible = false;
        EmptyView.IsVisible = true;
        EmptyTitle.Text = "Пусто";
        EmptyHint.Text = "Постройте обход, чтобы увидеть очередь или стек.";
        CountText.Text = "0 вершин";
        TitleText.Text = "Очередь";
        OrderText.Text = "";
        FlowText.Text = "";
    }

    private void BuildQueue(IReadOnlyList<FrontierEntry> entries, bool animate)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (i > 0)
            {
                QueueItems.Children.Add(new TextBlock
                {
                    Text = "→",
                    Classes = { "fArrow" }
                });
            }
            QueueItems.Children.Add(CreateCard(entries[i], i, isStack: false, animate));
        }
    }

    private void BuildStack(IReadOnlyList<FrontierEntry> entries, bool animate)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            StackItems.Children.Add(CreateCard(entries[i], i, isStack: true, animate));
        }
    }

    private Border CreateCard(FrontierEntry entry, int position, bool isStack, bool animate)
    {
        var label = new TextBlock
        {
            Text = entry.Label,
            Classes = { "mono" },
            FontSize = 17,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 150
        };
        var caption = new TextBlock
        {
            Text = entry.Caption,
            Classes = { "tiny" },
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsVisible = entry.HasCaption
        };
        var content = new StackPanel
        {
            Spacing = 1,
            Children = { label, caption }
        };

        var card = new Border
        {
            Classes = { "fCard" },
            Child = content,
            MinWidth = isStack ? 118 : 54,
            MaxWidth = isStack ? 220 : 160
        };
        if (entry.IsFirst) card.Classes.Add("first");
        if (entry.IsNew) card.Classes.Add("added");
        ToolTip.SetTip(card, entry.HasCaption
            ? $"{entry.Label} · {entry.Caption}"
            : entry.Label);

        if (animate && MotionSettings.Enabled)
        {
            card.Opacity = 0;
            _ = RevealAsync(card, position * 36);
        }
        else
        {
            card.Opacity = 1;
        }
        return card;
    }

    private static async Task RevealAsync(Border card, int delay)
    {
        try
        {
            await Task.Delay(Math.Max(delay, 1));
            card.Opacity = 1;
        }
        catch
        {
            // The card can be detached while a new step is being rendered.
        }
    }

    private static string VertexCount(int count)
    {
        int mod100 = count % 100;
        int mod10 = count % 10;
        if (mod100 is >= 11 and <= 14) return $"{count} вершин";
        if (mod10 == 1) return $"{count} вершина";
        if (mod10 is 2 or 3 or 4) return $"{count} вершины";
        return $"{count} вершин";
    }
}
