using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Logging;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Views;

/// <summary>What Windows shares about the person, switched the way Settings switches it.</summary>
public sealed partial class PrivacyPage : Page
{
    public PrivacyPage()
    {
        ViewModel = App.Services.GetRequiredService<PrivacyViewModel>();
        BrowserData = App.Services.GetRequiredService<BrowserDataViewModel>();
        InitializeComponent();
        Loaded += PrivacyPage_Loaded;
    }

    public PrivacyViewModel ViewModel { get; }

    public BrowserDataViewModel BrowserData { get; }

    private async void PrivacyPage_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await BrowserData.LoadAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            await App.Services.GetRequiredService<IAppLogger>().LogErrorAsync("Reading browser data failed.", ex);
        }
    }

    /// <summary>The preview: names each profile and kind, says cookies sign you out, then clears.</summary>
    private async void ClearBrowserData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var chosen = BrowserData.Chosen;
            if (chosen.Count == 0)
            {
                return;
            }

            var localization = App.Services.GetRequiredService<ILocalizationService>();
            var lines = new StackPanel { Spacing = 8 };
            foreach (string line in BrowserData.DescribeChosen())
            {
                lines.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
            }

            if (BrowserData.ChosenIncludesCookies)
            {
                lines.Children.Add(new TextBlock
                {
                    Text = localization.GetString("BrowserDataConfirmSignsOut"),
                    TextWrapping = TextWrapping.Wrap,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                });
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = localization.GetString("BrowserDataConfirmTitle"),
                Content = lines,
                PrimaryButtonText = localization.GetString("BrowserDataConfirmPrimary"),
                CloseButtonText = localization.GetString("PrivacyRecentConfirmCancel"),
                DefaultButton = ContentDialogButton.Close,
                PrimaryButtonStyle = (Style)Application.Current.Resources["DotifyPrimaryButtonStyle"],
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await BrowserData.ClearAsync(chosen, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            await App.Services.GetRequiredService<IAppLogger>().LogErrorAsync("Clearing browser data failed.", ex);
        }
    }

    /// <summary>
    /// The preview: names each list and its count, and says it goes to quarantine, before anything
    /// is cleared (ADR-0006).
    /// </summary>
    private async void ClearRecent_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var chosen = ViewModel.ChosenLists;
            var localization = App.Services.GetRequiredService<ILocalizationService>();
            var lines = new StackPanel { Spacing = 8 };

            if (chosen.Count == 0)
            {
                lines.Children.Add(new TextBlock { Text = localization.GetString("PrivacyRecentNothingChosen"), TextWrapping = TextWrapping.Wrap });
                await new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Content = lines,
                    CloseButtonText = localization.GetString("PrivacyRecentConfirmCancel"),
                }.ShowAsync();
                return;
            }

            foreach (var row in chosen)
            {
                lines.Children.Add(new TextBlock { Text = $"{row.Name}: {row.CountDisplay}", TextWrapping = TextWrapping.Wrap });
            }

            lines.Children.Add(new TextBlock
            {
                Text = localization.GetString("PrivacyRecentConfirmUndo"),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["DotifyHintTextStyle"],
            });

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = localization.GetString("PrivacyRecentConfirmTitle"),
                Content = lines,
                PrimaryButtonText = localization.GetString("PrivacyRecentConfirmPrimary"),
                CloseButtonText = localization.GetString("PrivacyRecentConfirmCancel"),
                DefaultButton = ContentDialogButton.Close,
                PrimaryButtonStyle = (Style)Application.Current.Resources["DotifyPrimaryButtonStyle"],
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.ClearRecentListsAsync(chosen, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            await App.Services.GetRequiredService<IAppLogger>().LogErrorAsync("Clearing recent lists failed.", ex);
        }
    }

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
