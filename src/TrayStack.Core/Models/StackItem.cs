namespace TrayStack.Core.Models;

/// <summary>
/// Represents a file or folder entry displayed in a folder stack flyout.
/// </summary>
public sealed class StackItem
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required bool IsDirectory { get; init; }
    public required DateTime LastWriteTime { get; init; }
    public required DateTime CreationTime { get; init; }
    public required long Size { get; init; }
    public required string Extension { get; init; }
}
