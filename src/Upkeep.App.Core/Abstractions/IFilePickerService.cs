namespace Upkeep.App.Core.Abstractions;

/// <summary>Windows' file picker, for choosing files one by one.</summary>
public interface IFilePickerService
{
    /// <summary>The chosen files' full paths; empty if the user closed the picker.</summary>
    Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken cancellationToken = default);
}
