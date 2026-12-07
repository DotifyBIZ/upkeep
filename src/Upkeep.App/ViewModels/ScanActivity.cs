using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Files;

namespace Upkeep.App.ViewModels;

/// <summary>
/// One running scan, the way every page shows it: what is happening, how far it has got, and a
/// Cancel that works. Callers swap in new results only once the work has finished, so a cancelled
/// scan leaves the page's earlier results where they were.
/// </summary>
public sealed partial class ScanActivity : ObservableObject, IProgress<FileScanProgress>
{
    // ponytail: file scans report once per folder; a post per folder floods the UI thread, so
    // reports closer together than this are dropped.
    private const long ReportIntervalMilliseconds = 250;

    private readonly ILocalizationService _localization;
    private CancellationTokenSource? _cancellation;
    private SynchronizationContext? _context;
    private long _lastReport;

    public ScanActivity(ILocalizationService localization) => _localization = localization;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCancelled))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial string Label { get; private set; } = string.Empty;

    /// <summary>How far it has got, when the work reports it; otherwise null.</summary>
    [ObservableProperty]
    public partial string? Detail { get; private set; }

    /// <summary>False for work that must not be abandoned halfway, such as a request the
    /// elevated helper is answering.</summary>
    [ObservableProperty]
    public partial bool CanCancel { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCancelled))]
    public partial bool WasCancelled { get; private set; }

    public bool ShowCancelled => WasCancelled && !IsRunning;

    /// <summary>
    /// Runs <paramref name="work"/> with a token the Cancel button trips. Returns false when the
    /// user cancelled, or without running when another run is still going: one row, one Cancel,
    /// one run. A cancellation that came from <paramref name="cancellationToken"/> is rethrown,
    /// since the user did not ask for it.
    /// </summary>
    public async Task<bool> RunAsync(
        string label,
        Func<CancellationToken, Task> work,
        CancellationToken cancellationToken,
        bool canCancel = true)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsRunning)
        {
            return false;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cancellation;
        _context = SynchronizationContext.Current;
        Interlocked.Exchange(ref _lastReport, 0);

        Label = label;
        Detail = null;
        CanCancel = canCancel;
        WasCancelled = false;
        IsRunning = true;

        try
        {
            await work(cancellation.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            WasCancelled = true;
            return false;
        }
        finally
        {
            _cancellation = null;
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (CanCancel)
        {
            _cancellation?.Cancel();
        }
    }

    /// <summary>Called from the scanner's thread.</summary>
    public void Report(FileScanProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);

        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastReport);
        if (now - last < ReportIntervalMilliseconds || Interlocked.CompareExchange(ref _lastReport, now, last) != last)
        {
            return;
        }

        string detail = _localization.GetString("ScanFilesCheckedFormat", value.FilesExamined);
        if (_context is null)
        {
            Detail = detail;
        }
        else
        {
            _context.Post(_ => Detail = detail, null);
        }
    }
}
