using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Formatting;
using Upkeep.App.Core.Privacy;

namespace Upkeep.App.ViewModels;

/// <summary>One browser profile: history and cookies, each ticked separately. Nothing starts ticked.</summary>
public sealed partial class BrowserProfileRow : ObservableObject
{
    public BrowserProfileRow(BrowserProfile profile, string name)
    {
        Profile = profile;
        Name = name;
        HistoryDisplay = profile.HistoryBytes > 0 ? ByteSize.Format(profile.HistoryBytes) : string.Empty;
        CookiesDisplay = profile.CookieBytes > 0 ? ByteSize.Format(profile.CookieBytes) : string.Empty;
    }

    public BrowserProfile Profile { get; }

    /// <summary>"Google Chrome · Work".</summary>
    public string Name { get; }

    public string HistoryDisplay { get; }

    public string CookiesDisplay { get; }

    public bool IsRunning => Profile.IsBrowserRunning;

    public bool CanClearHistory => !IsRunning && Profile.HistoryBytes > 0;

    public bool CanClearCookies => !IsRunning && Profile.CookieBytes > 0;

    [ObservableProperty]
    public partial bool IsHistoryChecked { get; set; }

    [ObservableProperty]
    public partial bool IsCookiesChecked { get; set; }
}

/// <summary>
/// Privacy's browser data card (ADR-0014): every profile of Edge, Chrome, Brave and Firefox with
/// the size of its history and cookies. Both go to quarantine, so History can put them back.
/// </summary>
public sealed partial class BrowserDataViewModel : ObservableObject
{
    private readonly IBrowserDataCleaner _cleaner;
    private readonly ILocalizationService _localization;

    public BrowserDataViewModel(IBrowserDataCleaner cleaner, ILocalizationService localization)
    {
        _cleaner = cleaner;
        _localization = localization;
    }

    public ObservableCollection<BrowserProfileRow> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoProfiles))]
    public partial bool IsLoaded { get; set; }

    public bool HasNoProfiles => IsLoaded && Profiles.Count == 0;

    [ObservableProperty]
    public partial bool CanClear { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    /// <summary>What is ticked and still clearable, as the confirmation lists it.</summary>
    public IReadOnlyList<BrowserDataSelection> Chosen =>
    [
        .. Profiles.Where(row => row.IsHistoryChecked && row.CanClearHistory)
            .Select(row => new BrowserDataSelection(row.Profile.BrowserId, row.Profile.ProfileFolder, BrowserDataKind.History)),
        .. Profiles.Where(row => row.IsCookiesChecked && row.CanClearCookies)
            .Select(row => new BrowserDataSelection(row.Profile.BrowserId, row.Profile.ProfileFolder, BrowserDataKind.Cookies)),
    ];

    public bool ChosenIncludesCookies => Chosen.Any(selection => selection.Kind == BrowserDataKind.Cookies);

    /// <summary>The confirmation's lines, one per profile: "Google Chrome · Work: history, cookies".</summary>
    public IReadOnlyList<string> DescribeChosen() =>
    [
        .. Profiles
            .Select(row => (row.Name, Kinds: new[]
            {
                row.IsHistoryChecked && row.CanClearHistory ? _localization.GetString("BrowserDataHistoryWord") : null,
                row.IsCookiesChecked && row.CanClearCookies ? _localization.GetString("BrowserDataCookiesWord") : null,
            }.OfType<string>().ToList()))
            .Where(entry => entry.Kinds.Count > 0)
            .Select(entry => $"{entry.Name}: {string.Join(", ", entry.Kinds)}"),
    ];

    /// <summary>Reads what each profile holds. Changes nothing.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var profiles = await Task.Run(_cleaner.Scan, cancellationToken);

        foreach (var row in Profiles)
        {
            row.PropertyChanged -= OnRowChanged;
        }

        Profiles.Clear();
        foreach (var profile in profiles.Where(profile => profile.HistoryBytes > 0 || profile.CookieBytes > 0))
        {
            var row = new BrowserProfileRow(profile, $"{profile.BrowserName} · {profile.ProfileName}");
            row.PropertyChanged += OnRowChanged;
            Profiles.Add(row);
        }

        IsLoaded = true;
        OnPropertyChanged(nameof(HasNoProfiles));
        CanClear = false;
    }

    /// <summary>Clears what the person confirmed, then reads the profiles again.</summary>
    public async Task ClearAsync(IReadOnlyCollection<BrowserDataSelection> confirmed, CancellationToken cancellationToken)
    {
        var outcome = await _cleaner.ClearAsync(confirmed, cancellationToken);

        StatusMessage = outcome.SkippedCount > 0
            ? _localization.GetString("BrowserDataClearedSomeSkippedFormat", outcome.ClearedCount, outcome.SkippedCount)
            : _localization.GetString("BrowserDataClearedFormat", outcome.ClearedCount);

        await LoadAsync(cancellationToken);
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        CanClear = Chosen.Count > 0;
}
