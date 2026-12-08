using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace GraphLab.Controls;

public static class TheoryLayout
{
    public static readonly IValueConverter PanelWidth = new FuncValueConverter<bool, GridLength>(
        theorySelected => theorySelected ? GridLength.Star : new GridLength(390));
}
