using System.IO;
using System.Runtime.InteropServices;

namespace PictureViewWidget;

internal static class AlbumFileActions
{
    private const uint Silent = 0x0004;
    private const uint AllowUndo = 0x0040;
    private const uint NoErrorUi = 0x0400;
    private const uint NoRecursion = 0x1000;
    private const uint WarnOnPermanentDelete = 0x4000;
    private const uint RecycleOnDelete = 0x00080000;
    private static readonly Guid FileOperationId = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid ShellItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    public static void Reveal(string file)
    {
        if (!File.Exists(file))
            throw new FileNotFoundException(null, file);

        var item = ParsePath(file);
        try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0)); }
        finally { Marshal.FreeCoTaskMem(item); }
    }

    public static bool Recycle(string directory, string file, nint owner)
    {
        if (!IsInsideAlbum(directory, file) || !File.Exists(file))
            return false;

        var attributes = File.GetAttributes(file);
        var root = Path.GetPathRoot(file);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || root is null ||
            new DriveInfo(root).DriveType != DriveType.Fixed)
            return false;

        for (var relative = Path.GetDirectoryName(Path.GetRelativePath(directory, file)); !string.IsNullOrEmpty(relative);
            relative = Path.GetDirectoryName(relative))
        {
            if ((File.GetAttributes(Path.Combine(directory, relative)) & FileAttributes.ReparsePoint) != 0)
                return false;
        }

        var id = ParsePath(file);
        nint item = 0, callback = 0;
        IFileOperation? operation = null;
        var progress = new AlbumRecycleProgress();
        try
        {
            Marshal.ThrowExceptionForHR(SHCreateItemFromIDList(id, ShellItemId, out item));
            callback = Marshal.GetComInterfaceForObject(progress, typeof(IAlbumRecycleProgress));
            operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationId, throwOnError: true)!)!;
            Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(owner));
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags(Silent | AllowUndo | NoErrorUi | NoRecursion | WarnOnPermanentDelete | RecycleOnDelete));
            Marshal.ThrowExceptionForHR(operation.DeleteItem(item, callback));
            Marshal.ThrowExceptionForHR(operation.PerformOperations());
            Marshal.ThrowExceptionForHR(operation.GetAnyOperationsAborted(out var aborted));
            return !aborted && progress.Recycled && !File.Exists(file);
        }
        finally
        {
            if (operation is not null)
                Marshal.FinalReleaseComObject(operation);
            if (callback != 0)
                Marshal.Release(callback);
            if (item != 0)
                Marshal.Release(item);
            Marshal.FreeCoTaskMem(id);
        }
    }

    internal static bool IsInsideAlbum(string directory, string file)
    {
        if (!Path.IsPathFullyQualified(directory) || !Path.IsPathFullyQualified(file))
            return false;

        var relative = Path.GetRelativePath(directory, file);
        return relative is not ("." or "..") && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static nint ParsePath(string path)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, 0, out var item, 0, out _));
        return item;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint bindingContext, out nint item, uint mask, out uint attributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHCreateItemFromIDList(nint id, in Guid interfaceId, out nint item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(nint item, uint count, nint items, uint flags);

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(nint sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage(nint message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint owner);
        [PreserveSig] int ApplyPropertiesToItem(nint item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(nint item, nint name, nint sink);
        [PreserveSig] int RenameItems(nint items, nint name);
        [PreserveSig] int MoveItem(nint item, nint destination, nint name, nint sink);
        [PreserveSig] int MoveItems(nint items, nint destination);
        [PreserveSig] int CopyItem(nint item, nint destination, nint name, nint sink);
        [PreserveSig] int CopyItems(nint items, nint destination);
        [PreserveSig] int DeleteItem(nint item, nint sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(nint destination, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}

[ComVisible(true), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAlbumRecycleProgress
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
    [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);
    [PreserveSig] int PreMoveItem(uint flags, nint item, nint destination, nint name);
    [PreserveSig] int PostMoveItem(uint flags, nint item, nint destination, nint name, int result, nint created);
    [PreserveSig] int PreCopyItem(uint flags, nint item, nint destination, nint name);
    [PreserveSig] int PostCopyItem(uint flags, nint item, nint destination, nint name, int result, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
    [PreserveSig] int PreNewItem(uint flags, nint destination, nint name);
    [PreserveSig] int PostNewItem(uint flags, nint destination, nint name, nint template, uint attributes, int result, nint created);
    [PreserveSig] int UpdateProgress(uint total, uint completed);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class AlbumRecycleProgress : IAlbumRecycleProgress
{
    private const uint DeleteRecycleIfPossible = 0x80;
    private const int Abort = unchecked((int)0x80004004);
    internal bool Recycled { get; private set; }

    // 不允许外壳按永久删除执行，并用回调返回的回收站项确认结果。
    public int PreDeleteItem(uint flags, nint item) => (flags & DeleteRecycleIfPossible) != 0 ? 0 : Abort;
    public int PostDeleteItem(uint flags, nint item, int result, nint created)
    {
        Recycled = result >= 0 && created != 0;
        return 0;
    }

    public int StartOperations() => 0;
    public int FinishOperations(int result) => 0;
    public int PreRenameItem(uint flags, nint item, nint name) => 0;
    public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => 0;
    public int PreMoveItem(uint flags, nint item, nint destination, nint name) => 0;
    public int PostMoveItem(uint flags, nint item, nint destination, nint name, int result, nint created) => 0;
    public int PreCopyItem(uint flags, nint item, nint destination, nint name) => 0;
    public int PostCopyItem(uint flags, nint item, nint destination, nint name, int result, nint created) => 0;
    public int PreNewItem(uint flags, nint destination, nint name) => 0;
    public int PostNewItem(uint flags, nint destination, nint name, nint template, uint attributes, int result, nint created) => 0;
    public int UpdateProgress(uint total, uint completed) => 0;
    public int ResetTimer() => 0;
    public int PauseTimer() => 0;
    public int ResumeTimer() => 0;
}
