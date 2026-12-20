using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SimpleRcon.Web;

/// <summary>
/// Opens Windows' own "choose a folder" or "choose a file" window on this PC, because a web page is
/// never told where a chosen file is. Only one is open at a time.
/// </summary>
public static partial class Picker
{
    static readonly SemaphoreSlim One = new(1, 1);

    public static bool Available => OperatingSystem.IsWindows();

    /// <param name="filter">For files: a name and pattern, such as ("Java", "java.exe;javaw.exe").</param>
    /// <returns>The chosen path, or null if the window was cancelled.</returns>
    public static async Task<string?> ChooseAsync(bool folder, string title, string? start, (string Name, string Pattern)? filter = null)
    {
        if (!OperatingSystem.IsWindows()) throw new UserError("Choosing with a window only works on Windows. Type the path instead.");
        if (!await One.WaitAsync(0))
            throw new UserError("A window to choose a folder or file is already open. Look for it on the taskbar.");
        try
        {
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            // The window needs a thread of its own, set up the way Windows windows expect.
            var thread = new Thread(() =>
            {
                try { done.SetResult(OperatingSystem.IsWindows() ? Show(folder, title, start, filter) : null); }
                catch (Exception e) { done.SetException(e); }
            }) { IsBackground = true, Name = "Picker" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return await done.Task;
        }
        finally { One.Release(); }
    }

    [SupportedOSPlatform("windows")]
    static string? Show(bool folder, string title, string? start, (string Name, string Pattern)? filter)
    {
        const uint PickFolders = 0x20, FileSystemOnly = 0x40, PathMustExist = 0x800, FileMustExist = 0x1000;
        const int Cancelled = unchecked((int)0x800704C7);

        var dialog = (IFileOpenDialog)new FileOpenDialog();
        try
        {
            dialog.SetOptions(FileSystemOnly | PathMustExist | (folder ? PickFolders : FileMustExist));
            dialog.SetTitle(title);
            if (!folder && filter is { } f) dialog.SetFileTypes(1, [new FilterSpec { Name = f.Name, Pattern = f.Pattern }]);
            if (StartFolder(start) is { } from && SHCreateItemFromParsingName(from, 0, typeof(IShellItem).GUID, out var item) == 0)
            {
                dialog.SetFolder(item);
                Marshal.ReleaseComObject(item);
            }
            // Shown in front of the browser window the person just clicked in.
            var shown = dialog.Show(GetForegroundWindow());
            if (shown == Cancelled) return null;
            Marshal.ThrowExceptionForHR(shown);
            dialog.GetResult(out var result);
            try
            {
                result.GetDisplayName(0x80058000, out var path); // The file system path.
                try { return Marshal.PtrToStringUni(path); }
                finally { Marshal.FreeCoTaskMem(path); }
            }
            finally { Marshal.ReleaseComObject(result); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    static string? StartFolder(string? start)
    {
        if (string.IsNullOrWhiteSpace(start)) return null;
        start = start.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(start)) return null;
        if (File.Exists(start)) return Path.GetDirectoryName(start);
        for (var dir = start; dir is not null; dir = Path.GetDirectoryName(dir))
            if (Directory.Exists(dir)) return dir;
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string Pattern;
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    class FileOpenDialog;

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOpenDialog
    {
        [PreserveSig] int Show(nint owner);
        void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray)] FilterSpec[] types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(nint events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName(out nint name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
        void AddPlace(IShellItem item, int place);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
        void Close(int result);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(nint filter);
        void GetResults(out nint items);
        void GetSelectedItems(out nint items);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint context, ref Guid handler, ref Guid id, out nint result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind, out nint name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, nint context, [MarshalAs(UnmanagedType.LPStruct)] Guid id, out IShellItem item);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();
}
