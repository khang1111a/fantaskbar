using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace FanTaskbar
{
    public class RunningWindowInfo
    {
        public IntPtr Hwnd { get; set; }
        public uint ProcessId { get; set; }
        public string ProcessName { get; set; }
        public string ExecutablePath { get; set; }
        public string ClassName { get; set; }
        public string Title { get; set; }
        public bool IsMinimized { get; set; }
        public bool IsForeground { get; set; }
    }

    public static class ShortcutResolver
    {
        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("0000010b-0000-0000-C000-000000000046")]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig]
            int IsDirty();
            void Load([In, MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([In, MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [In, MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([In, MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([In, MarshalAs(UnmanagedType.LPWStr)] string ppszFileName);
        }

        public static string ResolveTargetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            string expanded = Environment.ExpandEnvironmentVariables(path);
            if (!string.Equals(Path.GetExtension(expanded), ".lnk", StringComparison.OrdinalIgnoreCase))
                return expanded;

            if (!File.Exists(expanded))
                return expanded;

            try
            {
                var link = (IShellLinkW)new ShellLink();
                var file = (IPersistFile)link;
                file.Load(expanded, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                Marshal.ReleaseComObject(link);
                string target = sb.ToString();
                if (!string.IsNullOrWhiteSpace(target))
                    return Environment.ExpandEnvironmentVariables(target);
            }
            catch
            {
                // Fallback to original path
            }

            return expanded;
        }
    }

    public static class WindowTracker
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_APPWINDOW = 0x00040000L;
        private const uint GW_OWNER = 4;
        private const int DWMWA_CLOAKED = 14;
        private const int SW_RESTORE = 9;
        private const int SW_MINIMIZE = 6;
        private const int SW_SHOW = 5;
        private const uint WM_CLOSE = 0x0010;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        public static List<RunningWindowInfo> CaptureTaskbarWindows(IntPtr ignoreHwnd)
        {
            var list = new List<RunningWindowInfo>();
            IntPtr fg = GetForegroundWindow();
            uint selfPid = (uint)Process.GetCurrentProcess().Id;

            EnumWindows((hWnd, lParam) =>
            {
                if (hWnd == ignoreHwnd) return true;
                if (!IsWindowVisible(hWnd)) return true;

                int titleLen = GetWindowTextLength(hWnd);
                if (titleLen <= 0) return true;

                long exStyle = GetWindowLongPtr64(hWnd, GWL_EXSTYLE).ToInt64();
                if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

                IntPtr owner = GetWindow(hWnd, GW_OWNER);
                if (owner != IntPtr.Zero && (exStyle & WS_EX_APPWINDOW) == 0) return true;

                int cloaked = 0;
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0 || pid == selfPid) return true;

                var clsSb = new StringBuilder(128);
                GetClassName(hWnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();

                // Skip shell desktop/taskbar windows
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                    return true;

                var titleSb = new StringBuilder(titleLen + 1);
                GetWindowText(hWnd, titleSb, titleSb.Capacity);
                string title = titleSb.ToString();

                string exePath = GetProcessImagePath(pid);
                string procName = !string.IsNullOrEmpty(exePath)
                    ? Path.GetFileNameWithoutExtension(exePath)
                    : string.Empty;

                list.Add(new RunningWindowInfo
                {
                    Hwnd = hWnd,
                    ProcessId = pid,
                    ProcessName = procName,
                    ExecutablePath = exePath ?? string.Empty,
                    ClassName = cls,
                    Title = title,
                    IsMinimized = IsIconic(hWnd),
                    IsForeground = (hWnd == fg)
                });

                return true;
            }, IntPtr.Zero);

            return list;
        }

        public static List<RunningWindowInfo> MatchWindowsForItem(FanItem item, List<RunningWindowInfo> allWindows)
        {
            var matched = new List<RunningWindowInfo>();
            if (item == null || item.IsMoreFolderItem || allWindows == null || allWindows.Count == 0)
                return matched;

            string targetPath = item.ResolvedTargetPath ?? string.Empty;
            bool isLnkUnresolved = string.Equals(Path.GetExtension(targetPath), ".lnk", StringComparison.OrdinalIgnoreCase);
            string targetExeName = !string.IsNullOrWhiteSpace(targetPath)
                ? Path.GetFileNameWithoutExtension(targetPath)
                : string.Empty;
            string normTarget = NormalizeKey(targetExeName);
            string normItemName = NormalizeKey(item.Name);

            bool isExplorer = string.Equals(targetExeName, "explorer", StringComparison.OrdinalIgnoreCase);

            foreach (var w in allWindows)
            {
                if (isExplorer)
                {
                    if (string.Equals(w.ClassName, "CabinetWClass", StringComparison.OrdinalIgnoreCase))
                        matched.Add(w);
                    continue;
                }

                // 1. Exact exe path match
                if (!isLnkUnresolved && !string.IsNullOrEmpty(targetPath) && !string.IsNullOrEmpty(w.ExecutablePath) &&
                    string.Equals(w.ExecutablePath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(w);
                    continue;
                }

                // 2. Normalized process name match (handles "CC Switch" <-> "cc-switch", "DeepSeek Harness" <-> "deepseek-harness", etc.)
                string normProc = NormalizeKey(w.ProcessName);
                if (!string.IsNullOrEmpty(normProc) &&
                    ((!string.IsNullOrEmpty(normTarget) && normProc == normTarget) ||
                     (!string.IsNullOrEmpty(normItemName) && normProc == normItemName)))
                {
                    matched.Add(w);
                    continue;
                }

                // 3. MSIX/UWP AppsFolder shortcut fallback: match window title or package folder path
                if (isLnkUnresolved && !string.IsNullOrWhiteSpace(item.Name))
                {
                    if (w.Title.IndexOf(item.Name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (!string.IsNullOrEmpty(w.ExecutablePath) &&
                         w.ExecutablePath.IndexOf(normItemName, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        matched.Add(w);
                        continue;
                    }
                }

                // 4. Modern UWP ApplicationFrameHost match (e.g., calc.exe -> "计算器" / "Calculator")
                if (string.Equals(w.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(item.Name) &&
                    w.Title.IndexOf(item.Name, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matched.Add(w);
                }
            }

            return matched;
        }

        private static string NormalizeKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        public static void ActivateOrMinimizeWindow(RunningWindowInfo win)
        {
            if (win == null || win.Hwnd == IntPtr.Zero)
                return;

            if (win.IsForeground && !win.IsMinimized)
            {
                ShowWindowAsync(win.Hwnd, SW_MINIMIZE);
                return;
            }

            ActivateWindow(win.Hwnd);
        }

        public static void ActivateWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;

            if (IsIconic(hWnd))
                ShowWindowAsync(hWnd, SW_RESTORE);
            else
                ShowWindowAsync(hWnd, SW_SHOW);

            uint fgThread = 0;
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                uint fgPid;
                fgThread = GetWindowThreadProcessId(fg, out fgPid);
            }
            uint curThread = GetCurrentThreadId();

            bool attached = false;
            try
            {
                if (fgThread != 0 && fgThread != curThread)
                    attached = AttachThreadInput(curThread, fgThread, true);

                SetForegroundWindow(hWnd);
            }
            finally
            {
                if (attached)
                    AttachThreadInput(curThread, fgThread, false);
            }
        }

        public static void CloseWindow(IntPtr hWnd)
        {
            if (hWnd != IntPtr.Zero)
                PostMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        private static string GetProcessImagePath(uint pid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
                return string.Empty;

            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                    return sb.ToString(0, size);
            }
            catch { }
            finally
            {
                CloseHandle(hProc);
            }
            return string.Empty;
        }
    }
}
