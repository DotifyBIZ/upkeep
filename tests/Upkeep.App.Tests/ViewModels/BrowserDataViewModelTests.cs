using Upkeep.App.Core.Privacy;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class BrowserDataViewModelTests
{
    private readonly FakeBrowserDataCleaner _cleaner = new();

    private BrowserDataViewModel CreateViewModel() => new(_cleaner, new FakeLocalizationService());

    private static BrowserProfile Profile(string folder, bool running = false, long history = 100, long cookies = 50) =>
        new("chrome", "Google Chrome", folder, folder, running, history, cookies);

    [Fact]
    public async Task LoadAsync_NothingStartsTicked()
    {
        _cleaner.Profiles.Add(Profile("Default"));
        var viewModel = CreateViewModel();

        await viewModel.LoadAsync(CancellationToken.None);

        var row = Assert.Single(viewModel.Profiles);
        Assert.False(row.IsHistoryChecked);
        Assert.False(row.IsCookiesChecked);
        Assert.False(viewModel.CanClear);
    }

    [Fact]
    public async Task LoadAsync_ProfileWithNothingInIt_IsNotListed()
    {
        _cleaner.Profiles.Add(Profile("Empty", history: 0, cookies: 0));
        var viewModel = CreateViewModel();

        await viewModel.LoadAsync(CancellationToken.None);

        Assert.True(viewModel.HasNoProfiles);
    }

    [Fact]
    public async Task Chosen_RunningBrowser_IsNeverChosenEvenIfTicked()
    {
        _cleaner.Profiles.Add(Profile("Default", running: true));
        var viewModel = CreateViewModel();
        await viewModel.LoadAsync(CancellationToken.None);

        viewModel.Profiles[0].IsCookiesChecked = true;

        Assert.Empty(viewModel.Chosen);
        Assert.False(viewModel.CanClear);
    }

    [Fact]
    public async Task ClearAsync_SendsWhatWasTickedAndSaysCookiesWereIncluded()
    {
        _cleaner.Profiles.Add(Profile("Default"));
        var viewModel = CreateViewModel();
        await viewModel.LoadAsync(CancellationToken.None);

        viewModel.Profiles[0].IsCookiesChecked = true;
        Assert.True(viewModel.CanClear);
        Assert.True(viewModel.ChosenIncludesCookies);
        Assert.Equal("Google Chrome · Default: BrowserDataCookiesWord", Assert.Single(viewModel.DescribeChosen()));

        await viewModel.ClearAsync(viewModel.Chosen, CancellationToken.None);

        var sent = Assert.Single(_cleaner.Cleared);
        Assert.Equal(new BrowserDataSelection("chrome", "Default", BrowserDataKind.Cookies), sent);
        Assert.Equal("BrowserDataClearedFormat(1)", viewModel.StatusMessage);
    }
}

/// <summary>Reports the profiles the test set and records what it was asked to clear.</summary>
public sealed class FakeBrowserDataCleaner : IBrowserDataCleaner
{
    public List<BrowserProfile> Profiles { get; } = [];

    public List<BrowserDataSelection> Cleared { get; } = [];

    public IReadOnlyList<BrowserProfile> Scan() => [.. Profiles];

    public Task<BrowserDataClearOutcome> ClearAsync(IReadOnlyCollection<BrowserDataSelection> selections, CancellationToken cancellationToken = default)
    {
        Cleared.AddRange(selections);
        return Task.FromResult(new BrowserDataClearOutcome("session", selections.Count, 0));
    }
}
