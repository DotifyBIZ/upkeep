using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Upkeep.App.Core.Logging;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Views;

/// <summary>What Windows shares about the person, switched the way Settings switches it.</summary>
public sealed partial class PrivacyPage : Page
{
    public PrivacyPage()
    {
        ViewModel = App.Services.GetRequiredService<PrivacyViewModel>();
        InitializeComponent();
    }

    public PrivacyViewModel ViewModel { get; }

    // The row is the switch's DataContext. IsLoaded: the binding sets the switch while the page
    // loads, which is not the person asking.
    private async void Switch_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { IsLoaded: true, DataContext: PrivacySwitchRow row } toggle || toggle.IsOn == row.IsOn)
        {
            return;
        }

        try
        {
            await ViewModel.SetAsync(row, toggle.IsOn, CancellationToken.None);
            toggle.IsOn = row.IsOn;
        }
        catch (Exception ex)
        {
            await App.Services.GetRequiredService<IAppLogger>().LogErrorAsync("Changing a privacy setting failed.", ex);
        }
    }
}
