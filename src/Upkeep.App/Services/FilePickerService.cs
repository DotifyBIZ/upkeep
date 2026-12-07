using Upkeep.App.Core.Abstractions;
using Windows.Storage.Pickers;

namespace Upkeep.App.Services;

/// <summary>Wraps Windows' file picker; like the folder picker, it needs the window handle unpackaged.</summary>
public sealed class FilePickerService : IFilePickerService
{
    public async Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken cancellationToken = default)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add("*");

        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);

        var files = await picker.PickMultipleFilesAsync().AsTask(cancellationToken);
        return [.. files.Select(file => file.Path).Where(path => !string.IsNullOrEmpty(path))];
    }
}
