using System.IO;
using TrayStack.Core.Models;
using TrayStack.Native;

namespace TrayStack.Core.Services;

/// <summary>
/// Enumerates, filters, and sorts items for a folder stack using Explorer-grade rules.
/// </summary>
public sealed class FolderStackService
{
    public IReadOnlyList<StackItem> GetItems(
        string folderPath,
        int maxItems = 50,
        StackSortField sortField = StackSortField.ModifiedTime,
        bool descending = true,
        bool foldersFirst = true)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return Array.Empty<StackItem>();
        }

        var items = new List<StackItem>();
        var dirInfo = new DirectoryInfo(folderPath);

        try
        {
            foreach (FileSystemInfo entry in dirInfo.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    continue;
                }

                bool isDir = entry is DirectoryInfo;
                long size = entry is FileInfo fi ? fi.Length : 0;

                items.Add(new StackItem
                {
                    Name = entry.Name,
                    FullPath = entry.FullName,
                    IsDirectory = isDir,
                    LastWriteTime = entry.LastWriteTime,
                    CreationTime = entry.CreationTime,
                    Size = size,
                    Extension = isDir ? string.Empty : entry.Extension
                });
            }
        }
        catch
        {
            // Ignore inaccessible directories/entries during enumeration.
        }

        items.Sort((a, b) => CompareItems(a, b, sortField, descending, foldersFirst));

        if (maxItems > 0 && items.Count > maxItems)
        {
            return items.Take(maxItems).ToList();
        }

        return items;
    }

    private static int CompareItems(
        StackItem a,
        StackItem b,
        StackSortField sortField,
        bool descending,
        bool foldersFirst)
    {
        if (foldersFirst && a.IsDirectory != b.IsDirectory)
        {
            return a.IsDirectory ? -1 : 1;
        }

        int cmp = sortField switch
        {
            StackSortField.CreationTime => a.CreationTime.CompareTo(b.CreationTime),
            StackSortField.Name => ShellHelper.CompareLogical(a.Name, b.Name),
            StackSortField.FileType => CompareFileType(a, b),
            StackSortField.FileSize => CompareFileSize(a, b),
            _ => a.LastWriteTime.CompareTo(b.LastWriteTime)
        };

        if (cmp == 0 && sortField != StackSortField.Name)
        {
            cmp = ShellHelper.CompareLogical(a.Name, b.Name);
        }

        return descending ? -cmp : cmp;
    }

    private static int CompareFileType(StackItem a, StackItem b)
    {
        int extCmp = ShellHelper.CompareLogical(a.Extension, b.Extension);
        return extCmp != 0 ? extCmp : ShellHelper.CompareLogical(a.Name, b.Name);
    }

    private static int CompareFileSize(StackItem a, StackItem b)
    {
        int sizeCmp = a.Size.CompareTo(b.Size);
        return sizeCmp != 0 ? sizeCmp : ShellHelper.CompareLogical(a.Name, b.Name);
    }

    /// <summary>
    /// Moves dropped files or folders into the target folder.
    /// </summary>
    public static void MoveItemsIntoFolder(IEnumerable<string> sourcePaths, string targetFolder)
    {
        if (!Directory.Exists(targetFolder)) return;

        foreach (string src in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(src)) continue;

            string name = Path.GetFileName(src.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(name)) continue;

            string dest = Path.Combine(targetFolder, name);
            if (string.Equals(src, dest, StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                if (File.Exists(src))
                {
                    File.Move(src, dest, overwrite: false);
                }
                else if (Directory.Exists(src))
                {
                    Directory.Move(src, dest);
                }
            }
            catch
            {
                // Skip items that cannot be moved (e.g., name collision or locked file).
            }
        }
    }
}
