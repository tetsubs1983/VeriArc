using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace VeriArc.Gui;

internal static class ShellUtil
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr[]? apidl, uint flags);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public static bool IsShiftDown => (GetAsyncKeyState(0x10) & 0x8000) != 0;

    /// <summary>エクスプローラーで項目を選択した状態で表示する (既に開いている窓があればそれを使う)。</summary>
    public static void SelectInExplorer(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        string folder = Path.GetDirectoryName(paths[0].TrimEnd('\\'))!;
        var items = paths.Where(p => string.Equals(Path.GetDirectoryName(p.TrimEnd('\\')), folder, StringComparison.OrdinalIgnoreCase)).ToList();
        IntPtr folderPidl = IntPtr.Zero;
        var pidls = new List<IntPtr>();
        try
        {
            if (SHParseDisplayName(folder, IntPtr.Zero, out folderPidl, 0, out _) != 0) throw new IOException();
            foreach (var p in items)
                if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) == 0) pidls.Add(pidl);
            if (SHOpenFolderAndSelectItems(folderPidl, (uint)pidls.Count, pidls.ToArray(), 0) != 0) throw new IOException();
        }
        catch
        {
            OpenFolder(folder);
        }
        finally
        {
            foreach (var p in pidls) CoTaskMemFree(p);
            if (folderPidl != IntPtr.Zero) CoTaskMemFree(folderPidl);
        }
    }

    public static void OpenFolder(string folder)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); } catch { }
    }

    public static void OpenFile(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    /// <summary>ごみ箱へ移す (元に戻せる削除)。</summary>
    public static bool Recycle(IEnumerable<string> paths)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3,   // FO_DELETE
            pFrom = string.Join("\0", paths) + "\0\0",
            fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400,   // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI
        };
        return SHFileOperation(ref op) == 0 && op.fAnyOperationsAborted == 0;
    }
}
