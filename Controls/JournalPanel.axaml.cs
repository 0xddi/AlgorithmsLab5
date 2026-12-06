using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace GraphLab.Controls;

public partial class JournalPanel : UserControl
{
    public JournalPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => ScrollToCurrent();
    }

    public void SetEntries(IReadOnlyList<string> entries)
    {
        JournalItems.ItemsSource = entries;
        EntryCount.Text = entries.Count == 1 ? "1 запись" : $"{entries.Count} записей";
        Dispatcher.UIThread.Post(ScrollToCurrent, DispatcherPriority.Background);
    }

    public void SetMessage(string text)
    {
        SetEntries(new[] { text });
    }

    private void ScrollToCurrent()
    {
        double offset = JournalItems.ItemCount > 1
            ? Math.Max(0, JournalScroll.Extent.Height - JournalScroll.Viewport.Height)
            : 0;
        JournalScroll.Offset = new Vector(0, offset);
    }
}
