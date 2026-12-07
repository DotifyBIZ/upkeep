using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Views;

public sealed partial class ScanProgressRow : UserControl
{
    public static readonly DependencyProperty ActivityProperty = DependencyProperty.Register(
        nameof(Activity),
        typeof(ScanActivity),
        typeof(ScanProgressRow),
        new PropertyMetadata(null));

    public ScanProgressRow() => InitializeComponent();

    public ScanActivity? Activity
    {
        get => (ScanActivity?)GetValue(ActivityProperty);
        set => SetValue(ActivityProperty, value);
    }
}
