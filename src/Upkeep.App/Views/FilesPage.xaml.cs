using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Logging;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Views;

/// <summary>
/// Duplicates, large and forgotten files, and where the space went. Which tab is showing is view
/// state and stays here; everything about what the scans find, and what removing something means,
/// lives in the view model.
/// </summary>
public sealed partial class FilesPage : Page
{
    private readonly ILocalizationService _localization;

    public FilesPage()
    {
        ViewModel = App.Services.GetRequiredService<FilesViewModel>();
        Shredder = App.Services.GetRequiredService<ShredderViewModel>();
        _localization = App.Services.GetRequiredService<ILocalizationService>();
        InitializeComponent();
    }

    public FilesViewModel ViewModel { get; }

    public ShredderViewModel Shredder { get; }

    private string SelectedTab => (Tabs.SelectedItem?.Tag as string) ?? "Duplicates";

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        string tab = SelectedTab;

        DuplicatesPanel.Visibility = tab == "Duplicates" ? Visibility.Visible : Visibility.Collapsed;
        LargePanel.Visibility = tab == "Large" ? Visibility.Visible : Visibility.Collapsed;
        UsagePanel.Visibility = tab == "Usage" ? Visibility.Visible : Visibility.Collapsed;
        ShredderPanel.Visibility = tab == "Shredder" ? Visibility.Visible : Visibility.Collapsed;

        // The shredder works on files picked one by one, not on the folders the scans share.
        SharedScanArea.Visibility = tab == "Shredder" ? Visibility.Collapsed : Visibility.Visible;

        // Only duplicates and large files have anything to act on; the treemap is a view, not a
        // selection, so the action bar would be a dead control there.
        ActionBar.Visibility = tab is "Usage" or "Shredder" ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The preview names each file and what happens to it, says when recovery may still be
    /// possible or a cloud copy stays, and that this can't be undone, before anything is shredded.
    /// </summary>
    private async void ChooseShred_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await Shredder.ChooseAsync(CancellationToken.None))
            {
                return;
            }

            var lines = new StackPanel { Spacing = 8, MaxWidth = 460 };
            foreach (var row in Shredder.Rows)
            {
                var line = new Grid { ColumnSpacing = 12, Opacity = row.CanShred ? 1 : 0.6 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.Children.Add(new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis });
                var detail = new TextBlock { Text = row.Detail, Style = (Style)Application.Current.Resources["DotifyHintTextStyle"] };
                Grid.SetColumn(detail, 1);
                line.Children.Add(detail);
                lines.Children.Add(line);
            }

            if (Shredder.RecoveryMayRemain)
            {
                lines.Children.Add(Note(_localization.GetString("ShredderSsdNote")));
            }

            if (Shredder.AnyCloudSynced)
            {
                lines.Children.Add(Note(_localization.GetString("ShredderCloudNote")));
            }

            lines.Children.Add(new TextBlock
            {
                Text = _localization.GetString("ShredderCantUndo"),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DotifyColorWarningTextBrush"],
            });

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = Shredder.Title,
                Content = new ScrollViewer { Content = lines, MaxHeight = 420 },
                PrimaryButtonText = _localization.GetString("ShredderConfirmPrimary"),
                IsPrimaryButtonEnabled = Shredder.CanShred,
                CloseButtonText = _localization.GetString("CleanupConfirmCancel"),
                DefaultButton = ContentDialogButton.Close,
                PrimaryButtonStyle = (Style)Application.Current.Resources["DotifyPrimaryButtonStyle"],
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await Shredder.ShredAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            await App.Services.GetRequiredService<IAppLogger>().LogErrorAsync("Shredding failed.", ex);
        }

        static Border Note(string text) => new()
        {
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DotifyColorWarningLightBrush"],
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DotifyColorWarningTextBrush"],
            },
        };
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        // async void is unavoidable on a XAML handler, so nothing escapes it.
        try
        {
            switch (SelectedTab)
            {
                case "Large":
                    await ViewModel.ScanLargeFilesAsync(CancellationToken.None);
                    break;
                case "Usage":
                    await ViewModel.ScanUsageAsync(CancellationToken.None);
                    break;
                default:
                    await ViewModel.ScanDuplicatesAsync(CancellationToken.None);
                    break;
            }
        }
        catch (Exception ex)
        {
            await App.Services.GetRequiredService<IAppLogger>().LogErrorAsync("A file scan failed to start.", ex);
        }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await ConfirmAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.RemoveSelectedAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            await App.Services.GetRequiredService<IAppLogger>().LogErrorAsync("Removing files failed to start.", ex);
        }
    }

    /// <summary>
    /// Permanent deletion gets its own confirmation wording. Moving to quarantine is recoverable
    /// for a week; deleting is not, and the dialog has to be honest about which one is about to
    /// happen.
    /// </summary>
    private async Task<ContentDialogResult> ConfirmAsync()
    {
        int count = ViewModel.SelectedPaths().Count();

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _localization.GetString(
                ViewModel.DeletePermanently ? "FilesConfirmDeleteTitleFormat" : "FilesConfirmQuarantineTitleFormat",
                count),
            Content = new TextBlock
            {
                Text = _localization.GetString(ViewModel.DeletePermanently ? "FilesConfirmDeleteBody" : "FilesConfirmQuarantineBody"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440,
            },
            PrimaryButtonText = _localization.GetString(ViewModel.DeletePermanently ? "FilesConfirmDeletePrimary" : "FilesConfirmQuarantinePrimary"),
            CloseButtonText = _localization.GetString("CleanupConfirmCancel"),
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["DotifyPrimaryButtonStyle"],
        };

        return await dialog.ShowAsync();
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string folder })
        {
            ViewModel.RemoveFolder(folder);
        }
    }
}
