using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Cylearun.Diagnostics;

// Vista+ COM shell folder picker compatible with Windows 7 SP1–11 without System.Windows.Forms.
internal static class FolderPicker
{
    public static string? Pick(Window owner, string? initialDirectory = null)
    {
        var dialog = (IFileDialog)new FileOpenDialog();
        try
        {
            const uint pickFolders = 0x20, forceFileSystem = 0x40, noChangeDir = 0x8, dontAddToRecent = 0x02000000;
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | pickFolders | forceFileSystem | noChangeDir | dontAddToRecent);
            dialog.SetTitle("选择《虚幻》/《光锥》游戏根目录");
            dialog.SetOkButtonLabel("选择目录");

            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                Guid iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(Path.GetFullPath(initialDirectory), IntPtr.Zero, in iid, out var initial) == 0)
                {
                    try { dialog.SetFolder(initial); }
                    finally { Marshal.ReleaseComObject(initial); }
                }
            }

            int hr = dialog.Show(new WindowInteropHelper(owner).Handle);
            if (hr == unchecked((int)0x800704C7)) return null; // ERROR_CANCELLED
            Marshal.ThrowExceptionForHR(hr);
            dialog.GetResult(out IShellItem folder);
            try
            {
                folder.GetDisplayName(0x80058000, out string path); // SIGDN_FILESYSPATH
                return path;
            }
            finally { Marshal.ReleaseComObject(folder); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr pbc, in Guid riid, out IShellItem item);

    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    private class FileOpenDialog { }

    // Unused slots preserve the native IModalWindow -> IFileDialog vtable order through GetResult.
    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes();
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem folder);
        void SetFolder(IShellItem folder);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName();
        void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel();
        void GetResult(out IShellItem result);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }
}
