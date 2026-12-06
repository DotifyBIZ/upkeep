using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class PrivacyViewModelTests : IDisposable
{
    private readonly string _journalDirectory = Path.Combine(Path.GetTempPath(), $"upkeep-privacy-vm-{Guid.NewGuid():N}");
    private readonly FakePrivacySettings _settings = new();
    private readonly SessionJournal _journal;

    public PrivacyViewModelTests() => _journal = new SessionJournal(_journalDirectory);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _journal.Dispose();

        try
        {
            Directory.Delete(_journalDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }

    private PrivacyViewModel Create() => new(_settings, _journal, new FakeLocalizationService(), new FakeAppLogger());

    private static PrivacySwitchRow Row(PrivacyViewModel viewModel, string id) => viewModel.Switches.Single(row => row.Id == id);

    [Fact]
    public void Load_ListsEverySwitchWithItsResourceNames()
    {
        var viewModel = Create();

        Assert.Equal(PrivacySettings.Switches.Count, viewModel.Switches.Count);
        var row = Row(viewModel, PrivacySettings.AdvertisingId);
        Assert.Equal("PrivacyAdvertisingId", row.Name);
        Assert.Equal("PrivacyAdvertisingIdDetail", row.Detail);
        Assert.True(row.IsOn);
    }

    [Fact]
    public void Load_SetByPolicy_HidesTheSwitch()
    {
        _settings.Managed.Add(PrivacySettings.AdvertisingId);

        var row = Row(Create(), PrivacySettings.AdvertisingId);

        Assert.False(row.IsSwitchVisible);
        Assert.False(row.IsOn);
    }

    [Fact]
    public async Task Set_JournalsACompletedRevertablePrivacySession()
    {
        var viewModel = Create();

        await viewModel.SetAsync(Row(viewModel, PrivacySettings.LanguageList), false, CancellationToken.None);

        Assert.False(Row(viewModel, PrivacySettings.LanguageList).IsOn);
        var session = Assert.Single(await _journal.ListAsync());
        Assert.Equal(SessionKind.Privacy, session.Kind);
        Assert.NotNull(session.CompletedAt);
        var entry = Assert.IsType<SystemSettingChangedEntry>(Assert.Single(session.Entries));
        Assert.Equal(PrivacySettings.LanguageList, entry.SettingId);
        Assert.Equal(bool.TrueString, entry.PreviousValue);
        Assert.True(entry.Completed);
    }

    [Fact]
    public async Task Set_Refused_SaysSoAndShowsWhatWindowsHas()
    {
        _settings.Succeeds = false;
        var viewModel = Create();

        await viewModel.SetAsync(Row(viewModel, PrivacySettings.AdvertisingId), false, CancellationToken.None);

        Assert.True(Row(viewModel, PrivacySettings.AdvertisingId).IsOn);
        Assert.True(viewModel.HasStatusMessage);
        Assert.False(Assert.Single(Assert.Single(await _journal.ListAsync()).Entries).Completed);
    }

    [Fact]
    public async Task Set_ManagedOrUnchanged_WritesNothing()
    {
        _settings.Managed.Add(PrivacySettings.AdvertisingId);
        var viewModel = Create();

        await viewModel.SetAsync(Row(viewModel, PrivacySettings.AdvertisingId), true, CancellationToken.None);
        await viewModel.SetAsync(Row(viewModel, PrivacySettings.TrackAppLaunches), true, CancellationToken.None);

        Assert.Empty(_settings.Changes);
        Assert.Empty(await _journal.ListAsync());
    }

    [Theory]
    [InlineData("privacy-advertising-id", "PrivacyAdvertisingId")]
    [InlineData("privacy-track-app-launches", "PrivacyTrackAppLaunches")]
    public void ResourceKey_IsPascalCase(string id, string expected) =>
        Assert.Equal(expected, PrivacyViewModel.ResourceKey(id));
}

/// <summary>Every switch starts on; tests turn some off or hand them to Group Policy.</summary>
public sealed class FakePrivacySettings : IPrivacySettings
{
    private readonly Dictionary<string, bool> _on = PrivacySettings.Switches.ToDictionary(item => item.Id, _ => true);

    public HashSet<string> Managed { get; } = [];

    public bool Succeeds { get; set; } = true;

    public List<(string Id, bool Enabled)> Changes { get; } = [];

    public IReadOnlyList<PrivacySwitchState> Read() =>
        [.. PrivacySettings.Switches.Select(item => new PrivacySwitchState(item, !Managed.Contains(item.Id) && _on[item.Id], Managed.Contains(item.Id)))];

    public bool SetEnabled(string id, bool enabled, out string? failure)
    {
        Changes.Add((id, enabled));
        failure = Succeeds ? null : "Access is denied.";
        if (Succeeds)
        {
            _on[id] = enabled;
        }

        return Succeeds;
    }
}
