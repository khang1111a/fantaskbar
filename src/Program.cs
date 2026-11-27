using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FanTaskbar
{
    public static class Program
    {
        private const string MutexName = @"Local\FanTaskbar_SingleInstance_v1";
        private const string IpcWindowTitle = "FanTaskbar_IPC_Window_v1";
        private const int WM_COPYDATA = 0x004A;
        private static readonly IntPtr IPC_TAG = new IntPtr(0x46414E31); // "FAN1"

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int awareness);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, ref COPYDATASTRUCT lParam);

        private static Application _app;
        private static AppConfig _config;
        private static FanWindow _fanWindow;
        private static GroupManagerWindow _groupManager;
        private static TrayController _tray;
        private static FileSystemWatcher _folderWatcher;
        private static FileSystemWatcher _groupsWatcher;
        private static FileSystemWatcher _configWatcher;
        private static DispatcherTimer _reloadDebounceTimer;
        private static readonly Dictionary<string, List<FanItem>> _groupCache =
            new Dictionary<string, List<FanItem>>(StringComparer.OrdinalIgnoreCase);

        [STAThread]
        public static void Main(string[] args)
        {
            EnableDpiAwareness();

            bool daemonOnly = false;
            bool exitCommand = false;
            bool manageCommand = false;
            string buildPinGroup = null;
            string requestedGroup = null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--daemon", StringComparison.OrdinalIgnoreCase))
                    daemonOnly = true;
                else if (string.Equals(arg, "--exit", StringComparison.OrdinalIgnoreCase))
                    exitCommand = true;
                else if (string.Equals(arg, "--manage", StringComparison.OrdinalIgnoreCase))
                    manageCommand = true;
                else if (string.Equals(arg, "--build-pin", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    buildPinGroup = args[++i];
                else if ((string.Equals(arg, "--group", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(arg, "--folder", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length)
                {
                    requestedGroup = args[++i];
                }
            }

            if (!string.IsNullOrWhiteSpace(buildPinGroup))
            {
                GroupShortcutBuilder.CreatePinnableGroupShortcut(ConfigManager.GetBaseDirectory(), buildPinGroup);
                return;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    IntPtr hwnd = WaitForIpcWindow(1200);
                    if (hwnd != IntPtr.Zero)
                    {
                        if (exitCommand)
                        {
                            SendCopyData(hwnd, "EXIT");
                        }
                        else if (manageCommand)
                        {
                            SendCopyData(hwnd, "MANAGE");
                        }
                        else if (!daemonOnly)
                        {
                            if (string.IsNullOrWhiteSpace(requestedGroup))
                            {
                                SendCopyData(hwnd, "MANAGE");
                            }
                            else
                            {
                                POINT pt;
                                GetCursorPos(out pt);
                                string payload = string.Format("TOGGLE|{0}|{1}|{2}", pt.X, pt.Y, requestedGroup);
                                SendCopyData(hwnd, payload);
                            }
                        }
                    }
                    return;
                }

                if (exitCommand)
                    return;

                RunDaemon(daemonOnly, manageCommand, requestedGroup);
            }
        }

        private static void SendCopyData(IntPtr hwnd, string message)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message + "\0");
            IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
                var cds = new COPYDATASTRUCT
                {
                    dwData = IPC_TAG,
                    cbData = bytes.Length,
                    lpData = ptr
                };
                SendMessage(hwnd, WM_COPYDATA, IntPtr.Zero, ref cds);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        private static IntPtr WaitForIpcWindow(int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                IntPtr hwnd = FindWindow(null, IpcWindowTitle);
                if (hwnd != IntPtr.Zero)
                    return hwnd;
                Thread.Sleep(20);
            }
            return IntPtr.Zero;
        }

        private static void EnableDpiAwareness()
        {
            try { SetProcessDpiAwareness(2); }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        private static void RunDaemon(bool daemonOnly, bool openManager, string initialGroup)
        {
            _app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };

            _config = ConfigManager.Load();
            _fanWindow = new FanWindow(_config)
            {
                Title = IpcWindowTitle
            };

            IntPtr hwnd = new WindowInteropHelper(_fanWindow).EnsureHandle();
            var source = HwndSource.FromHwnd(hwnd);
            if (source != null)
            {
                source.AddHook(WndProc);
            }

            _reloadDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _reloadDebounceTimer.Tick += (s, e) =>
            {
                _reloadDebounceTimer.Stop();
                ReloadAll();
            };

            ReloadAll();
            SetupWatchers();

            bool showTray = _config.Appearance == null || _config.Appearance.ShowTrayIcon;
            _tray = new TrayController(showTray);
            _tray.ManageGroupsRequested += () => _app.Dispatcher.BeginInvoke(new Action(OpenGroupManager));
            _tray.ReloadRequested += () => _app.Dispatcher.BeginInvoke(new Action(ReloadAll));
            _tray.EditConfigRequested += () =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(ConfigManager.GetConfigPath()) { UseShellExecute = true });
                }
                catch { }
            };
            _tray.ExitRequested += () => _app.Dispatcher.BeginInvoke(new Action(Shutdown));

            if (openManager || (!daemonOnly && string.IsNullOrWhiteSpace(initialGroup)))
            {
                _app.Dispatcher.BeginInvoke(new Action(OpenGroupManager), DispatcherPriority.Loaded);
            }
            else if (!daemonOnly)
            {
                _app.Dispatcher.BeginInvoke(new Action(() =>
                {
                    POINT pt;
                    GetCursorPos(out pt);
                    ToggleGroupAt(pt.X, pt.Y, initialGroup);
                }), DispatcherPriority.Loaded);
            }

            _app.Run();
        }

        private static void ToggleGroupAt(int x, int y, string groupKey)
        {
            string key = groupKey ?? string.Empty;
            List<FanItem> items;
            if (!_groupCache.TryGetValue(key, out items))
            {
                items = ShortcutLoader.LoadItems(_config, ConfigManager.GetBaseDirectory(), key);
                _groupCache[key] = items;
            }

            bool sameGroupAlreadyOpen = _fanWindow.IsFanOpen &&
                string.Equals(_fanWindow.CurrentGroupKey, key, StringComparison.OrdinalIgnoreCase);

            if (sameGroupAlreadyOpen)
            {
                _fanWindow.Collapse();
                return;
            }

            // Clicking the same taskbar icon a 2nd time first triggers Deactivated -> Collapse on mouse-down,
            // then sends TOGGLE on mouse-up ~100-350ms later; suppress re-opening so 2nd click cleanly closes it.
            if (_fanWindow.WasRecentlyCollapsedByDeactivate(key, 550))
            {
                return;
            }

            _fanWindow.UpdateData(_config, items, key);
            _fanWindow.OpenAtScreenPoint(x, y);
        }

        private static void OpenGroupManager()
        {
            if (_groupManager != null)
            {
                if (_groupManager.WindowState == WindowState.Minimized)
                    _groupManager.WindowState = WindowState.Normal;
                _groupManager.Activate();
                return;
            }

            _groupManager = new GroupManagerWindow(ConfigManager.GetBaseDirectory());
            _groupManager.GroupsChanged += () => _app.Dispatcher.BeginInvoke(new Action(ReloadAll));
            _groupManager.Closed += (s, e) => { _groupManager = null; };
            _groupManager.Show();
            _groupManager.Activate();
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_COPYDATA && lParam != IntPtr.Zero)
            {
                var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
                if (cds.dwData == IPC_TAG && cds.cbData > 0 && cds.lpData != IntPtr.Zero)
                {
                    byte[] bytes = new byte[cds.cbData];
                    Marshal.Copy(cds.lpData, bytes, 0, cds.cbData);
                    string payload = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                    HandleIpcCommand(payload);
                    handled = true;
                    return new IntPtr(1);
                }
            }
            return IntPtr.Zero;
        }

        private static void HandleIpcCommand(string payload)
        {
            if (payload == "EXIT")
            {
                _app.Dispatcher.BeginInvoke(new Action(Shutdown));
                return;
            }

            if (payload == "MANAGE")
            {
                _app.Dispatcher.BeginInvoke(new Action(OpenGroupManager));
                return;
            }

            if (payload.StartsWith("TOGGLE|", StringComparison.Ordinal))
            {
                string[] parts = payload.Split(new[] { '|' }, 4);
                int x, y;
                if (parts.Length >= 3 && int.TryParse(parts[1], out x) && int.TryParse(parts[2], out y))
                {
                    string group = parts.Length >= 4 ? parts[3] : string.Empty;
                    _app.Dispatcher.BeginInvoke(new Action(() => ToggleGroupAt(x, y, group)));
                }
            }
        }

        private static void ReloadAll()
        {
            try
            {
                _config = ConfigManager.Load();
                _groupCache.Clear();

                string baseDir = ConfigManager.GetBaseDirectory();
                var defaultItems = ShortcutLoader.LoadItems(_config, baseDir, string.Empty);
                _groupCache[string.Empty] = defaultItems;
                _fanWindow.UpdateData(_config, defaultItems, string.Empty);

                if (_tray != null && _config.Appearance != null)
                {
                    _tray.SetVisible(_config.Appearance.ShowTrayIcon);
                }
                SetupFolderWatchers();
            }
            catch { }
        }

        private static void ScheduleReload()
        {
            if (_fanWindow == null) return;
            _fanWindow.Dispatcher.BeginInvoke(new Action(() =>
            {
                _reloadDebounceTimer.Stop();
                _reloadDebounceTimer.Start();
            }));
        }

        private static void SetupWatchers()
        {
            SetupFolderWatchers();

            try
            {
                string baseDir = ConfigManager.GetBaseDirectory();
                _configWatcher = new FileSystemWatcher(baseDir, "config.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    EnableRaisingEvents = true
                };
                _configWatcher.Changed += (s, e) => ScheduleReload();
                _configWatcher.Created += (s, e) => ScheduleReload();
                _configWatcher.Renamed += (s, e) => ScheduleReload();
            }
            catch { }
        }

        private static void SetupFolderWatchers()
        {
            string baseDir = ConfigManager.GetBaseDirectory();
            try
            {
                string folder = _config.ResolveShortcutsFolder(baseDir);
                if (!Directory.Exists(folder))
                    Directory.CreateDirectory(folder);

                if (_folderWatcher == null || !string.Equals(_folderWatcher.Path, folder, StringComparison.OrdinalIgnoreCase))
                {
                    if (_folderWatcher != null) _folderWatcher.Dispose();
                    _folderWatcher = new FileSystemWatcher(folder)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                        EnableRaisingEvents = true
                    };
                    _folderWatcher.Created += (s, e) => ScheduleReload();
                    _folderWatcher.Deleted += (s, e) => ScheduleReload();
                    _folderWatcher.Renamed += (s, e) => ScheduleReload();
                    _folderWatcher.Changed += (s, e) => ScheduleReload();
                }
            }
            catch { }

            try
            {
                string groupsRoot = ShortcutLoader.GetGroupsRoot(baseDir);
                if (!Directory.Exists(groupsRoot))
                    Directory.CreateDirectory(groupsRoot);

                if (_groupsWatcher == null)
                {
                    _groupsWatcher = new FileSystemWatcher(groupsRoot)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    _groupsWatcher.Created += (s, e) => ScheduleReload();
                    _groupsWatcher.Deleted += (s, e) => ScheduleReload();
                    _groupsWatcher.Renamed += (s, e) => ScheduleReload();
                    _groupsWatcher.Changed += (s, e) => ScheduleReload();
                }
            }
            catch { }
        }

        private static void Shutdown()
        {
            try { if (_folderWatcher != null) _folderWatcher.Dispose(); } catch { }
            try { if (_groupsWatcher != null) _groupsWatcher.Dispose(); } catch { }
            try { if (_configWatcher != null) _configWatcher.Dispose(); } catch { }
            try { if (_tray != null) _tray.Dispose(); } catch { }
            try { if (_groupManager != null) _groupManager.Close(); } catch { }
            try { if (_fanWindow != null) _fanWindow.Close(); } catch { }
            if (_app != null) _app.Shutdown();
        }
    }
}
