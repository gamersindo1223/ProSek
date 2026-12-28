using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ProSek.Viewer
{
    // Native Windows Vista+ IFileDialog folder & file picker (with legacy Win32 fallback).
    // Zero external DLL dependencies.
    internal static class WinFolderPicker
    {
        const uint FOS_NOCHANGEDIR = 0x00000008;
        const uint FOS_PICKFOLDERS = 0x00000020;
        const uint FOS_FORCEFILESYSTEM = 0x00000040;
        const uint FOS_FILEMUSTEXIST = 0x00001000;
        const uint SIGDN_FILESYSPATH = 0x80058000;

        static readonly Guid CLSID_FileOpenDialog = new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
        static readonly Guid IID_IShellItem = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");

        const uint BIF_RETURNONLYFSDIRS = 0x0001;
        const uint BIF_NEWDIALOGSTYLE = 0x0040;
        const uint BIF_USENEWUI = 0x0050;
        const uint BIF_NONEWFOLDERBUTTON = 0x0200;
        const uint BFFM_INITIALIZED = 1;
        const uint BFFM_SETSELECTIONW = 0x0467;

        delegate int BrowseCallbackProc(IntPtr hwnd, uint msg, IntPtr lParam, IntPtr lpData);

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            [PreserveSig] int SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            [PreserveSig] int SetFileTypeIndex(uint iFileType);
            [PreserveSig] int GetFileTypeIndex(out uint piFileType);
            [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
            [PreserveSig] int Unadvise(uint dwCookie);
            [PreserveSig] int SetOptions(uint fos);
            [PreserveSig] int GetOptions(out uint pfos);
            [PreserveSig] int SetDefaultFolder(IShellItem psi);
            [PreserveSig] int SetFolder(IShellItem psi);
            [PreserveSig] int GetFolder(out IShellItem ppsi);
            [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
            [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            [PreserveSig] int GetResult(out IShellItem ppsi);
            [PreserveSig] int AddPlace(IShellItem psi, int alignment);
            [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            [PreserveSig] int Close(int hr);
            [PreserveSig] int SetClientGuid(ref Guid guid);
            [PreserveSig] int ClearClientData();
            [PreserveSig] int SetFilter(IntPtr pFilter);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct BROWSEINFOW
        {
            public IntPtr hwndOwner;
            public IntPtr pidlRoot;
            public IntPtr pszDisplayName;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszTitle;
            public uint ulFlags;
            public BrowseCallbackProc lpfn;
            public IntPtr lParam;
            public int iImage;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OPENFILENAMEW
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpstrFilter;
            public IntPtr lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpstrInitialDir;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpstrTitle;
            public uint Flags;
            public short nFileOffset;
            public short nFileExtension;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetActiveWindow();

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHBrowseForFolderW(ref BROWSEINFOW lpbi);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern bool SHGetPathFromIDListW(IntPtr pidl, StringBuilder pszPath);

        [DllImport("ole32.dll")]
        static extern void CoTaskMemFree(IntPtr pv);

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetOpenFileNameW(ref OPENFILENAMEW lpofn);

        public static string PickFolder(string title, string initialPath = null)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            if (TryShowVistaDialog(title ?? "Select folder", initialPath, null, true, out string modern))
                return modern;
            return PickFolderLegacy(title, initialPath);
        }

        public static string PickFile(string title, string filter = "All Files\0*.*\0\0", string initialPath = null, string defaultName = null)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            string initDir = initialPath;
            try
            {
                if (!string.IsNullOrWhiteSpace(initDir) && File.Exists(initDir))
                    initDir = Path.GetDirectoryName(initDir);
            }
            catch { }
            if (TryShowVistaDialog(title ?? "Select file", initDir, defaultName, false, out string modern))
                return modern;
            return PickFileLegacy(title, filter, initDir);
        }

        static bool TryShowVistaDialog(string title, string initialDir, string defaultName, bool pickFolders, out string result)
        {
            result = null;
            IFileDialog dialog = null;
            IShellItem folderItem = null;
            IShellItem resultItem = null;
            try
            {
                var type = Type.GetTypeFromCLSID(CLSID_FileOpenDialog);
                if (type == null) return false;
                dialog = (IFileDialog)Activator.CreateInstance(type);
                dialog.GetOptions(out uint options);
                options |= FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR;
                options |= pickFolders ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST;
                dialog.SetOptions(options);
                if (!string.IsNullOrEmpty(title)) dialog.SetTitle(title);
                if (!string.IsNullOrEmpty(defaultName)) dialog.SetFileName(defaultName);
                if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
                {
                    var iid = IID_IShellItem;
                    if (SHCreateItemFromParsingName(Path.GetFullPath(initialDir), IntPtr.Zero, ref iid, out folderItem) == 0 && folderItem != null)
                        dialog.SetFolder(folderItem);
                }
                int hr = dialog.Show(GetActiveWindow());
                if (hr == 0 && dialog.GetResult(out resultItem) == 0 && resultItem != null)
                {
                    if (resultItem.GetDisplayName(SIGDN_FILESYSPATH, out string path) == 0 && !string.IsNullOrWhiteSpace(path))
                        result = path;
                }
                // Return true whether OK or Cancel so we do not open a second dialog on user cancel.
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (resultItem != null) Marshal.ReleaseComObject(resultItem);
                if (folderItem != null) Marshal.ReleaseComObject(folderItem);
                if (dialog != null) Marshal.ReleaseComObject(dialog);
            }
        }

        static string PickFolderLegacy(string title, string initialPath)
        {
            IntPtr displayBuf = IntPtr.Zero;
            IntPtr initPtr = IntPtr.Zero;
            IntPtr pidl = IntPtr.Zero;
            try
            {
                displayBuf = Marshal.AllocHGlobal(260 * 2);
                string init = !string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath)
                    ? Path.GetFullPath(initialPath) : null;
                if (init != null) initPtr = Marshal.StringToHGlobalUni(init);

                BrowseCallbackProc cb = (hwnd, msg, lp, data) =>
                {
                    if (msg == BFFM_INITIALIZED && data != IntPtr.Zero)
                        SendMessageW(hwnd, BFFM_SETSELECTIONW, new IntPtr(1), data);
                    return 0;
                };

                var bi = new BROWSEINFOW
                {
                    hwndOwner = GetActiveWindow(),
                    pszDisplayName = displayBuf,
                    lpszTitle = title ?? "Select folder",
                    ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE | BIF_USENEWUI | BIF_NONEWFOLDERBUTTON,
                    lpfn = cb,
                    lParam = initPtr,
                };
                pidl = SHBrowseForFolderW(ref bi);
                GC.KeepAlive(cb);
                if (pidl == IntPtr.Zero) return null;
                var sb = new StringBuilder(1024);
                return SHGetPathFromIDListW(pidl, sb) ? sb.ToString() : null;
            }
            catch { return null; }
            finally
            {
                if (pidl != IntPtr.Zero) CoTaskMemFree(pidl);
                if (initPtr != IntPtr.Zero) Marshal.FreeHGlobal(initPtr);
                if (displayBuf != IntPtr.Zero) Marshal.FreeHGlobal(displayBuf);
            }
        }

        static string PickFileLegacy(string title, string filter, string initialDir)
        {
            const int MaxChars = 1024;
            IntPtr fileBuf = IntPtr.Zero;
            try
            {
                fileBuf = Marshal.AllocHGlobal(MaxChars * 2);
                Marshal.WriteInt16(fileBuf, 0);
                var ofn = new OPENFILENAMEW
                {
                    lStructSize = Marshal.SizeOf<OPENFILENAMEW>(),
                    hwndOwner = GetActiveWindow(),
                    lpstrFilter = filter ?? "All Files\0*.*\0\0",
                    lpstrFile = fileBuf,
                    nMaxFile = MaxChars,
                    lpstrTitle = title ?? "Select file",
                    lpstrInitialDir = !string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir) ? initialDir : null,
                    Flags = 0x00080000 | 0x00001000 | 0x00000008,
                };
                return GetOpenFileNameW(ref ofn) ? Marshal.PtrToStringUni(fileBuf) : null;
            }
            catch { return null; }
            finally
            {
                if (fileBuf != IntPtr.Zero) Marshal.FreeHGlobal(fileBuf);
            }
        }
    }
}
