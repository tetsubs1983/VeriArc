using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;
using VeriArc.Extraction;

namespace VeriArc.Gui;

/// <summary>
/// インストールとアンインストール (現在のユーザーのみ・管理者権限不要)。
/// インストーラー (VeriArc-Setup.exe) は VeriArc.exe と同じ実行ファイルで、ファイル名に "Setup" が含まれていると
/// インストール画面になる。自分自身をインストール先へ VeriArc.exe としてコピーする。
///   インストール先: %LOCALAPPDATA%\Programs\VeriArc
///   スタートメニュー / デスクトップのショートカット、「設定 → アプリ」のアンインストール情報、右クリックメニュー、関連付け
/// </summary>
public static class Installer
{
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\VeriArc";

    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VeriArc");
    /// <summary>以前の版の既定のインストール先 (ユーザーフォルダ)。</summary>
    public static string OldPerUserDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VeriArc");
    private static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "VeriArc.lnk");
    private static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "VeriArc.lnk");

    public static string Version => typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>インストール済みなら、その場所と版。</summary>
    public static (string Dir, string Version)? Installed()
    {
        using var k = Registry.CurrentUser.OpenSubKey(UninstallKey);
        if (k?.GetValue("InstallLocation") is not string dir) return null;
        return (dir, k.GetValue("DisplayVersion") as string ?? "");
    }

    /// <summary>このプロセスがインストールされた VeriArc か。</summary>
    public static bool IsRunningInstalled() =>
        Installed() is { } i && string.Equals(Path.GetDirectoryName(Environment.ProcessPath), i.Dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>実行ファイル名から、インストーラーとして起動されたか。</summary>
    public static bool IsSetupExe() =>
        Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").Contains("setup", StringComparison.OrdinalIgnoreCase);

    public sealed class Options
    {
        public string Dir { get; set; } = DefaultDir;
        public bool StartMenu { get; set; } = true;
        public bool Desktop { get; set; }
        public bool ContextMenu { get; set; } = true;
        public bool Associate { get; set; } = true;
        public bool MakeDefault { get; set; } = true;
        public List<string> Extensions { get; set; } = ShellIntegration.AssociationCandidates.Where(c => c.Default).Select(c => c.Ext).ToList();
    }

    /// <summary>インストール先の VeriArc.exe が動いていれば、そのプロセス。</summary>
    public static List<Process> RunningInstances(string dir)
    {
        string target = Path.Combine(dir, "VeriArc.exe");
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName("VeriArc"))
        {
            try
            {
                if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase)) list.Add(p);
            }
            catch { }
        }
        return list;
    }

    /// <summary>
    /// インストールする。戻り値はインストールした VeriArc.exe。
    /// Program Files など書き込みに管理者権限が必要な場所では、ファイルのコピーだけを管理者として実行する
    /// (UAC の確認が 1 回出る)。右クリックメニュー・関連付け・ショートカットは、インストールした利用者本人に
    /// 登録するため、管理者ではなく通常の権限のまま行う。
    /// </summary>
    public static string Install(Options o, AppSettings settings, Action<string> step)
    {
        string dir = Path.GetFullPath(o.Dir);
        string exe = Path.Combine(dir, "VeriArc.exe");
        var previous = Installed();

        step("ファイルをコピーしています");
        if (NeedsElevation(dir))
        {
            step("  Program Files への書き込みのため、管理者の許可を求めています...");
            int code = RunElevated(Environment.ProcessPath!, $"--elevated-copy \"{dir}\"");
            if (code != 0) throw new IOException(code == -1
                ? "管理者の許可が得られなかったため、インストールを中止しました。ユーザーフォルダなど別の場所を選ぶこともできます。"
                : $"ファイルをコピーできませんでした (コード {code})。");
        }
        else CopyFiles(dir);

        step("ショートカットを作成しています");
        if (o.StartMenu) CreateShortcut(StartMenuLink, exe, "RAR / ZIP / 7z などを解凍・圧縮するアーカイバ"); else TryDelete(StartMenuLink);
        if (o.Desktop) CreateShortcut(DesktopLink, exe, "RAR / ZIP / 7z などを解凍・圧縮するアーカイバ"); else TryDelete(DesktopLink);

        step("エクスプローラーに登録しています");
        ShellIntegration.ExePath = exe;
        if (o.ContextMenu) ShellIntegration.RegisterMenu(settings.ContextMenuCascade, settings.DefaultFormat);
        else ShellIntegration.UnregisterMenu();
        if (o.Associate && o.Extensions.Count > 0)
        {
            ShellIntegration.RegisterAssociations(o.Extensions);
            settings.AssociatedExtensions = o.Extensions.ToList();
            if (o.MakeDefault)
            {
                var failed = ShellIntegration.MakeDefault(o.Extensions);
                if (failed.Count > 0) step("一部の種類は Windows に保護されているため、既定のアプリにできませんでした: " + string.Join(" ", failed.Select(x => "." + x)));
            }
        }

        step("アンインストール情報を登録しています");
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "VeriArc");
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", "VeriArc");
            k.SetValue("DisplayIcon", $"\"{exe}\",0");
            k.SetValue("InstallLocation", dir);
            k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            k.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --quiet");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("EstimatedSize", (int)(DirSize(dir) / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        try { settings.Save(); } catch { }

        // 以前の版を別の場所 (ユーザーフォルダなど) に入れていた場合は、古いファイルを片付ける
        if (previous is { } prev && !string.Equals(Path.GetFullPath(prev.Dir).TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(prev.Dir) && File.Exists(Path.Combine(prev.Dir, "VeriArc.exe")))
        {
            step($"以前のインストール先 ({prev.Dir}) を削除しています");
            if (NeedsElevation(prev.Dir)) RunElevated("cmd.exe", $"/c rmdir /s /q \"{prev.Dir.TrimEnd('\\')}\"");
            else ArchiveExtractor.ForceDelete(prev.Dir);
        }
        return exe;
    }

    /// <summary>実行ファイルとアイコン・ライセンス文をインストール先へ置く (管理者として実行されることがある)。</summary>
    public static void CopyFiles(string dir)
    {
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "VeriArc.exe");
        string self = Environment.ProcessPath!;
        if (!string.Equals(Path.GetFullPath(self), exe, StringComparison.OrdinalIgnoreCase))
        {
            string tmp = exe + ".new";
            File.Copy(self, tmp, overwrite: true);
            File.Move(tmp, exe, overwrite: true);
        }
        WriteResource("VeriArc.Gui.FileIcon", Path.Combine(dir, "VeriArcFile.ico"));
        WriteResource("VeriArc.7z.License.txt", Path.Combine(dir, "License-7-Zip.txt"), typeof(Extraction.ArchiveExtractor).Assembly);
        File.WriteAllText(Path.Combine(dir, "License.txt"),
            "VeriArc\r\n\r\n使用しているライブラリ:\r\n" +
            "  7-Zip (7z.dll) Copyright (C) Igor Pavlov — GNU LGPL + unRAR ライセンスの制限 (License-7-Zip.txt)\r\n" +
            "  SharpCompress — MIT License\r\n", new UTF8Encoding(true));
    }

    /// <summary>その場所に書き込むのに管理者権限が必要か (実際に書いてみて判定する)。</summary>
    public static bool NeedsElevation(string dir)
    {
        try
        {
            // まだ無いフォルダは、存在する親で判定する
            string probeDir = dir;
            while (!Directory.Exists(probeDir) && Path.GetDirectoryName(probeDir) is string parent) probeDir = parent;
            string probe = Path.Combine(probeDir, $".veriarc-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return false;
        }
        catch (UnauthorizedAccessException) { return true; }
        catch (IOException) { return true; }
    }

    /// <summary>管理者として実行して終了を待つ。UAC で拒否されたら -1。</summary>
    private static int RunElevated(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetTempPath(),
            });
            if (p == null) return -1;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -1; }   // UAC で「いいえ」
    }

    /// <summary>アンインストールする。インストール先のフォルダは、このプロセスの終了後に削除する。</summary>
    public static void Uninstall(bool removeSettings)
    {
        var info = Installed();
        ShellIntegration.UnregisterMenu();
        ShellIntegration.UnregisterAssociations();
        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\VeriArc", throwOnMissingSubKey: false);

        // 7z.dll の展開先と一時フォルダ
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VeriArc");
        ArchiveExtractor.ForceDelete(local);
        ArchiveExtractor.ForceDelete(App.TempRoot);
        if (removeSettings) ArchiveExtractor.ForceDelete(AppSettings.Dir);

        if (info is { } i && Directory.Exists(i.Dir))
        {
            string dir = i.Dir.TrimEnd('\\');
            // 実行中の exe は消せないので、終了後に cmd で消す
            bool self = string.Equals(Path.GetDirectoryName(Environment.ProcessPath), dir, StringComparison.OrdinalIgnoreCase);
            string cmd = $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{dir}\"";
            if (NeedsElevation(dir))
            {
                // Program Files は管理者として削除する (このプロセスの終了を待ってから)
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                    {
                        UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetTempPath(),
                    });
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    throw new IOException($"管理者の許可が得られなかったため、フォルダを削除できませんでした。手動で削除してください:\n{dir}");
                }
            }
            else if (self)
            {
                Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetTempPath(),
                });
            }
            else ArchiveExtractor.ForceDelete(dir);
        }
    }

    // ------------------------------------------------------------------ 補助

    private static void WriteResource(string name, string path, System.Reflection.Assembly? asm = null)
    {
        using var s = (asm ?? typeof(Installer).Assembly).GetManifestResourceStream(name);
        if (s == null) return;
        using var fs = File.Create(path);
        s.CopyTo(fs);
    }

    private static long DirSize(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch { return 0; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    private static void CreateShortcut(string lnk, string target, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
        link.SetDescription(description);
        link.SetIconLocation(target, 0);
        ((IPersistFile)link).Save(lnk, true);
        Marshal.FinalReleaseComObject(link);
    }
}
