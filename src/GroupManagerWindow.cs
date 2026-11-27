using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FanTaskbar
{
    public static class GroupShortcutBuilder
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

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr pwszVal;
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint cProps);
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            int Commit();
        }

        private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new PROPERTYKEY
        {
            fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            pid = 5
        };

        public static string CreatePinnableGroupShortcut(string baseDir, string groupName)
        {
            string groupDir = Path.Combine(ShortcutLoader.GetGroupsRoot(baseDir), groupName);
            if (!Directory.Exists(groupDir))
                Directory.CreateDirectory(groupDir);

            string pinsDir = Path.Combine(baseDir, "taskbar_pins");
            if (!Directory.Exists(pinsDir))
                Directory.CreateDirectory(pinsDir);

            string iconsDir = Path.Combine(baseDir, "assets", "group_icons");
            if (!Directory.Exists(iconsDir))
                Directory.CreateDirectory(iconsDir);

            string icoPath = Path.Combine(iconsDir, SanitizeFileName(groupName) + ".ico");
            BuildCompositeFolderIcon(groupDir, icoPath);

            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            string lnkPath = Path.Combine(pinsDir, SanitizeFileName(groupName) + ".lnk");
            string aumid = "FanTaskbar.Group." + ComputeShortHash(groupName);

            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(exePath);
                link.SetArguments(string.Format("--group \"{0}\"", groupName));
                link.SetWorkingDirectory(baseDir);
                link.SetDescription("FanTaskbar 扇形文件夹 - " + groupName);
                link.SetIconLocation(icoPath, 0);

                // Set unique AppUserModelID so Windows lets user pin multiple separate group folders on taskbar
                var propStore = (IPropertyStore)link;
                var pk = PKEY_AppUserModel_ID;
                var pv = new PROPVARIANT
                {
                    vt = 31, // VT_LPWSTR
                    pwszVal = Marshal.StringToCoTaskMemUni(aumid)
                };
                try
                {
                    propStore.SetValue(ref pk, ref pv);
                    propStore.Commit();
                }
                finally
                {
                    if (pv.pwszVal != IntPtr.Zero)
                        Marshal.FreeCoTaskMem(pv.pwszVal);
                }

                var file = (IPersistFile)link;
                file.Save(lnkPath, true);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }

            return lnkPath;
        }

        public static void CreateShortcutToApp(string targetAppPath, string destFolder)
        {
            if (!Directory.Exists(destFolder))
                Directory.CreateDirectory(destFolder);

            string ext = Path.GetExtension(targetAppPath).ToLowerInvariant();
            string fileName = Path.GetFileName(targetAppPath);

            if (ext == ".lnk" || ext == ".url")
            {
                string dest = Path.Combine(destFolder, fileName);
                if (!string.Equals(Path.GetFullPath(targetAppPath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    File.Copy(targetAppPath, dest, true);
                return;
            }

            string name = Path.GetFileNameWithoutExtension(targetAppPath);
            string lnkPath = Path.Combine(destFolder, SanitizeFileName(name) + ".lnk");

            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(targetAppPath);
                string wd = Path.GetDirectoryName(targetAppPath);
                if (!string.IsNullOrEmpty(wd))
                    link.SetWorkingDirectory(wd);
                var file = (IPersistFile)link;
                file.Save(lnkPath, true);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }

        private static void BuildCompositeFolderIcon(string groupDir, string outputIcoPath)
        {
            var files = Directory.GetFiles(groupDir)
                .Where(f =>
                {
                    string e = Path.GetExtension(f).ToLowerInvariant();
                    return e == ".lnk" || e == ".exe" || e == ".url";
                })
                .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase)
                .Take(4)
                .ToList();

            var appBitmaps = new List<Bitmap>();
            foreach (var f in files)
            {
                try
                {
                    var src = IconExtractor.ExtractHighResIcon(f, 96) as BitmapSource;
                    if (src != null)
                        appBitmaps.Add(BitmapSourceToGdiBitmap(src));
                }
                catch { }
            }

            try
            {
                int[] sizes = { 16, 32, 48, 256 };
                var pngDataList = new List<byte[]>();
                foreach (int sz in sizes)
                {
                    using (var bmp = RenderCompositeFolderBitmap(sz, appBitmaps))
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Png);
                        pngDataList.Add(ms.ToArray());
                    }
                }

                WriteMultiSizeIco(outputIcoPath, sizes, pngDataList);
            }
            finally
            {
                foreach (var b in appBitmaps) b.Dispose();
            }
        }

        private static Bitmap RenderCompositeFolderBitmap(int size, List<Bitmap> appIcons)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(System.Drawing.Color.Transparent);

                float s = size;
                float pad = s * 0.06f;
                var rect = new RectangleF(pad, pad, s - pad * 2, s - pad * 2);
                float r = s * 0.22f;

                using (var path = CreateRoundedRect(rect, r))
                using (var bg = new System.Drawing.Drawing2D.LinearGradientBrush(
                    rect,
                    System.Drawing.Color.FromArgb(242, 42, 52, 74),
                    System.Drawing.Color.FromArgb(248, 22, 27, 40),
                    90f))
                using (var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(140, 148, 184, 255), Math.Max(1f, s * 0.03f)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(pen, path);
                }

                if (appIcons.Count == 0)
                {
                    using (var fallback = TrayController.RenderFanBitmap(size))
                    {
                        g.DrawImage(fallback, 0, 0, size, size);
                    }
                    return bmp;
                }

                // Draw up to 4 app icons in a crisp 2x2 grid inside the folder tile
                float innerPad = s * 0.16f;
                float gap = s * 0.08f;
                float cell = (s - innerPad * 2 - gap) / 2f;

                for (int i = 0; i < Math.Min(4, appIcons.Count); i++)
                {
                    int col = i % 2;
                    int row = i / 2;
                    float x = innerPad + col * (cell + gap);
                    float y = innerPad + row * (cell + gap);
                    g.DrawImage(appIcons[i], x, y, cell, cell);
                }
            }
            return bmp;
        }

        private static Bitmap BitmapSourceToGdiBitmap(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                ms.Position = 0;
                using (var tmp = new Bitmap(ms))
                {
                    return new Bitmap(tmp);
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void WriteMultiSizeIco(string path, int[] sizes, List<byte[]> pngs)
        {
            using (var fs = File.Create(path))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)sizes.Length);

                int offset = 6 + (16 * sizes.Length);
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
                    bw.Write(dim);
                    bw.Write(dim);
                    bw.Write((byte)0);
                    bw.Write((byte)0);
                    bw.Write((ushort)1);
                    bw.Write((ushort)32);
                    bw.Write((uint)pngs[i].Length);
                    bw.Write((uint)offset);
                    offset += pngs[i].Length;
                }
                for (int i = 0; i < pngs.Count; i++)
                {
                    bw.Write(pngs[i]);
                }
            }
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }

        private static string ComputeShortHash(string input)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input.ToLowerInvariant()));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }

    public class GroupManagerWindow : Window
    {
        private readonly string _baseDir;
        private readonly ListBox _groupList;
        private readonly ListBox _appList;
        private readonly TextBox _newGroupBox;
        private readonly TextBlock _statusText;

        public event Action GroupsChanged;

        public GroupManagerWindow(string baseDir)
        {
            _baseDir = baseDir;

            Title = "FanTaskbar — 任务栏应用文件夹管理";
            Width = 660;
            Height = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(24, 26, 32));
            Foreground = System.Windows.Media.Brushes.White;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");

            var root = new Grid { Margin = new Thickness(16) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header
            var header = new TextBlock
            {
                Text = "选择多个应用组成文件夹，生成任务栏快捷方式并固定到任务栏；点击即可扇形展开并保留运行指示、窗口切换与右键菜单。",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(180, 190, 210)),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetColumnSpan(header, 3);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // Left column: Groups
            var leftPanel = new DockPanel();
            var newGroupBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var addGroupBtn = MakeButton("新建", 54);
            addGroupBtn.Click += (s, e) => CreateGroup();
            DockPanel.SetDock(addGroupBtn, Dock.Right);
            newGroupBar.Children.Add(addGroupBtn);

            _newGroupBox = new TextBox
            {
                Height = 28,
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(36, 40, 50)),
                Foreground = System.Windows.Media.Brushes.White,
                CaretBrush = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(70, 78, 96)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                Text = "开发工具"
            };
            newGroupBar.Children.Add(_newGroupBox);
            DockPanel.SetDock(newGroupBar, Dock.Top);
            leftPanel.Children.Add(newGroupBar);

            var delGroupBtn = MakeButton("删除选中分组", 0);
            delGroupBtn.Margin = new Thickness(0, 8, 0, 0);
            delGroupBtn.Click += (s, e) => DeleteSelectedGroup();
            DockPanel.SetDock(delGroupBtn, Dock.Bottom);
            leftPanel.Children.Add(delGroupBtn);

            _groupList = new ListBox
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 35, 44)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(58, 64, 80))
            };
            _groupList.SelectionChanged += (s, e) => RefreshAppList();
            leftPanel.Children.Add(_groupList);

            Grid.SetColumn(leftPanel, 0);
            Grid.SetRow(leftPanel, 1);
            root.Children.Add(leftPanel);

            // Right column: Apps inside selected group (supports Drag & Drop!)
            var rightPanel = new DockPanel();

            var appTopBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var addAppBtn = MakeButton("添加应用 (.exe / .lnk)", 0);
            addAppBtn.Padding = new Thickness(10, 4, 10, 4);
            addAppBtn.Margin = new Thickness(0, 0, 8, 0);
            addAppBtn.Click += (s, e) => AddAppsToSelectedGroup();

            var removeAppBtn = MakeButton("移除选中", 0);
            removeAppBtn.Padding = new Thickness(10, 4, 10, 4);
            removeAppBtn.Margin = new Thickness(0, 0, 8, 0);
            removeAppBtn.Click += (s, e) => RemoveSelectedApp();

            var openDirBtn = MakeButton("打开目录", 0);
            openDirBtn.Padding = new Thickness(10, 4, 10, 4);
            openDirBtn.Click += (s, e) => OpenSelectedGroupFolder();

            appTopBar.Children.Add(addAppBtn);
            appTopBar.Children.Add(removeAppBtn);
            appTopBar.Children.Add(openDirBtn);
            DockPanel.SetDock(appTopBar, Dock.Top);
            rightPanel.Children.Add(appTopBar);

            var pinBtn = MakeButton("生成任务栏文件夹图标 (.lnk) 以便固定到任务栏", 0);
            pinBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
            pinBtn.Height = 34;
            pinBtn.FontWeight = FontWeights.SemiBold;
            pinBtn.Margin = new Thickness(0, 8, 0, 0);
            pinBtn.Click += (s, e) => GeneratePinShortcut();
            DockPanel.SetDock(pinBtn, Dock.Bottom);
            rightPanel.Children.Add(pinBtn);

            _appList = new ListBox
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 35, 44)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(58, 64, 80)),
                AllowDrop = true
            };
            _appList.DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            _appList.Drop += OnAppListDrop;
            rightPanel.Children.Add(_appList);

            Grid.SetColumn(rightPanel, 2);
            Grid.SetRow(rightPanel, 1);
            root.Children.Add(rightPanel);

            // Status bar
            _statusText = new TextBlock
            {
                Text = "提示：可将桌面或开始菜单中的 .lnk / .exe 直接拖入右侧列表。",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 11.5,
                Margin = new Thickness(0, 10, 0, 0)
            };
            Grid.SetColumnSpan(_statusText, 3);
            Grid.SetRow(_statusText, 2);
            root.Children.Add(_statusText);

            Content = root;
            RefreshGroupList();
        }

        private static Button MakeButton(string text, double width)
        {
            var btn = new Button
            {
                Content = text,
                Height = 28,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(50, 56, 70)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(75, 84, 104)),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            if (width > 0) btn.Width = width;
            return btn;
        }

        private string SelectedGroupName
        {
            get { return _groupList.SelectedItem as string; }
        }

        private string SelectedGroupFolder
        {
            get
            {
                if (string.IsNullOrWhiteSpace(SelectedGroupName)) return null;
                return Path.Combine(ShortcutLoader.GetGroupsRoot(_baseDir), SelectedGroupName);
            }
        }

        private void RefreshGroupList(string selectName = null)
        {
            string root = ShortcutLoader.GetGroupsRoot(_baseDir);
            if (!Directory.Exists(root))
                Directory.CreateDirectory(root);

            var dirs = Directory.GetDirectories(root)
                .Select(Path.GetFileName)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            _groupList.ItemsSource = dirs;
            if (!string.IsNullOrEmpty(selectName) && dirs.Contains(selectName))
                _groupList.SelectedItem = selectName;
            else if (dirs.Count > 0 && _groupList.SelectedIndex < 0)
                _groupList.SelectedIndex = 0;

            RefreshAppList();
        }

        private void RefreshAppList()
        {
            string folder = SelectedGroupFolder;
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                _appList.ItemsSource = null;
                return;
            }

            var files = Directory.GetFiles(folder)
                .Where(f =>
                {
                    string e = Path.GetExtension(f).ToLowerInvariant();
                    return e == ".lnk" || e == ".exe" || e == ".url" || e == ".bat" || e == ".cmd";
                })
                .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase)
                .Select(Path.GetFileName)
                .ToList();

            _appList.ItemsSource = files;
        }

        private void CreateGroup()
        {
            string name = (_newGroupBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name)) return;

            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');

            string dir = Path.Combine(ShortcutLoader.GetGroupsRoot(_baseDir), name);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            RefreshGroupList(name);
            _statusText.Text = string.Format("已创建分组「{0}」，请添加应用并生成任务栏快捷方式。", name);
            NotifyChanged();
        }

        private void DeleteSelectedGroup()
        {
            string name = SelectedGroupName;
            string folder = SelectedGroupFolder;
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;

            if (MessageBox.Show(
                string.Format("确定删除分组「{0}」及其内的快捷方式副本吗？", name),
                "确认删除",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try { Directory.Delete(folder, true); } catch { }
            RefreshGroupList();
            NotifyChanged();
        }

        private void AddAppsToSelectedGroup()
        {
            string folder = SelectedGroupFolder;
            if (string.IsNullOrEmpty(folder))
            {
                _statusText.Text = "请先在左侧新建或选择一个分组。";
                return;
            }

            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要加入文件夹的应用或快捷方式",
                Multiselect = true,
                DereferenceLinks = false,
                Filter = "应用或快捷方式 (*.lnk;*.exe;*.url)|*.lnk;*.exe;*.url|所有文件 (*.*)|*.*"
            };

            if (dlg.ShowDialog(this) == true)
            {
                foreach (string file in dlg.FileNames)
                {
                    GroupShortcutBuilder.CreateShortcutToApp(file, folder);
                }
                RefreshAppList();
                _statusText.Text = string.Format("已添加 {0} 个应用到「{1}」。", dlg.FileNames.Length, SelectedGroupName);
                NotifyChanged();
            }
        }

        private void OnAppListDrop(object sender, DragEventArgs e)
        {
            string folder = SelectedGroupFolder;
            if (string.IsNullOrEmpty(folder))
            {
                _statusText.Text = "请先在左侧新建或选择一个分组。";
                return;
            }

            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;

            foreach (string f in files)
            {
                if (File.Exists(f))
                    GroupShortcutBuilder.CreateShortcutToApp(f, folder);
            }
            RefreshAppList();
            _statusText.Text = string.Format("已拖入 {0} 个应用到「{1}」。", files.Length, SelectedGroupName);
            NotifyChanged();
        }

        private void RemoveSelectedApp()
        {
            string folder = SelectedGroupFolder;
            string file = _appList.SelectedItem as string;
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(file)) return;

            try { File.Delete(Path.Combine(folder, file)); } catch { }
            RefreshAppList();
            NotifyChanged();
        }

        private void OpenSelectedGroupFolder()
        {
            string folder = SelectedGroupFolder;
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
        }

        private void GeneratePinShortcut()
        {
            string name = SelectedGroupName;
            if (string.IsNullOrEmpty(name))
            {
                _statusText.Text = "请先选择一个分组。";
                return;
            }

            try
            {
                string lnkPath = GroupShortcutBuilder.CreatePinnableGroupShortcut(_baseDir, name);
                _statusText.Text = string.Format("已生成「{0}.lnk」（含四宫格合成图标）— 右键该快捷方式选择「固定到任务栏」即可！", name);
                Process.Start(new ProcessStartInfo("explorer.exe", string.Format("/select,\"{0}\"", lnkPath))
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _statusText.Text = "生成快捷方式失败：" + ex.Message;
            }
        }

        private void NotifyChanged()
        {
            var handler = GroupsChanged;
            if (handler != null) handler();
        }
    }
}
