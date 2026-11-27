using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FanTaskbar
{
    public class TrayController : IDisposable
    {
        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "FanTaskbar";

        private readonly NotifyIcon _notifyIcon;
        private readonly ToolStripMenuItem _autoStartItem;
        private readonly Icon _trayIcon;

        public event Action ManageGroupsRequested;
        public event Action ReloadRequested;
        public event Action EditConfigRequested;
        public event Action ExitRequested;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public TrayController(bool visible)
        {
            _trayIcon = CreateFanIcon(32);

            var menu = new ContextMenuStrip();

            var manageItem = new ToolStripMenuItem("管理任务栏文件夹分组...");
            manageItem.Font = new Font(manageItem.Font, FontStyle.Bold);
            manageItem.Click += (s, e) =>
            {
                var handler = ManageGroupsRequested;
                if (handler != null) handler();
            };
            menu.Items.Add(manageItem);

            menu.Items.Add(new ToolStripSeparator());

            var editConfigItem = new ToolStripMenuItem("编辑配置 (config.json)");
            editConfigItem.Click += (s, e) =>
            {
                var handler = EditConfigRequested;
                if (handler != null) handler();
            };
            menu.Items.Add(editConfigItem);

            var reloadItem = new ToolStripMenuItem("重新加载图标");
            reloadItem.Click += (s, e) =>
            {
                var handler = ReloadRequested;
                if (handler != null) handler();
            };
            menu.Items.Add(reloadItem);

            menu.Items.Add(new ToolStripSeparator());

            _autoStartItem = new ToolStripMenuItem("开机自动后台启动")
            {
                Checked = IsAutoStartEnabled()
            };
            _autoStartItem.Click += (s, e) => ToggleAutoStart();
            menu.Items.Add(_autoStartItem);

            var exitItem = new ToolStripMenuItem("退出 FanTaskbar");
            exitItem.Click += (s, e) =>
            {
                var handler = ExitRequested;
                if (handler != null) handler();
            };
            menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon
            {
                Icon = _trayIcon,
                Text = "FanTaskbar - 扇形快捷方式堆栈",
                ContextMenuStrip = menu,
                Visible = visible
            };

            _notifyIcon.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    var handler = ManageGroupsRequested;
                    if (handler != null) handler();
                }
            };
        }

        public void SetVisible(bool visible)
        {
            _notifyIcon.Visible = visible;
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    var val = key.GetValue(AutoStartValueName) as string;
                    return !string.IsNullOrWhiteSpace(val);
                }
            }
            catch
            {
                return false;
            }
        }

        private void ToggleAutoStart()
        {
            try
            {
                bool enable = !IsAutoStartEnabled();
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exePath = Process.GetCurrentProcess().MainModule.FileName;
                        key.SetValue(AutoStartValueName, string.Format("\"{0}\" --daemon", exePath));
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                    }
                }
                _autoStartItem.Checked = enable;
            }
            catch { }
        }

        public static Bitmap RenderFanBitmap(int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);

                float s = size;

                // Draw 3 fanned rounded cards from back to front
                DrawFannedCard(g, s, -16f, Color.FromArgb(220, 99, 102, 241), Color.FromArgb(220, 79, 70, 229), -s * 0.06f, -s * 0.04f);
                DrawFannedCard(g, s, -4f, Color.FromArgb(240, 59, 130, 246), Color.FromArgb(240, 37, 99, 235), 0f, -s * 0.01f);
                DrawFannedCard(g, s, 9f, Color.FromArgb(255, 56, 189, 248), Color.FromArgb(255, 14, 165, 233), s * 0.06f, s * 0.03f);
            }
            return bmp;
        }

        private static void DrawFannedCard(Graphics g, float s, float angleDeg, Color topColor, Color bottomColor, float dx, float dy)
        {
            var state = g.Save();
            g.TranslateTransform(s * 0.5f + dx, s * 0.62f + dy);
            g.RotateTransform(angleDeg);

            float w = s * 0.50f;
            float h = s * 0.56f;
            float r = s * 0.13f;
            var rect = new RectangleF(-w * 0.5f, -h * 0.72f, w, h);

            using (var path = CreateRoundedRect(rect, r))
            using (var brush = new LinearGradientBrush(rect, topColor, bottomColor, 90f))
            using (var pen = new Pen(Color.FromArgb(140, 255, 255, 255), Math.Max(1f, s * 0.03f)))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            g.Restore(state);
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

        private static Icon CreateFanIcon(int size)
        {
            using (var bmp = RenderFanBitmap(size))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        public void Dispose()
        {
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            if (_trayIcon != null)
            {
                _trayIcon.Dispose();
            }
        }
    }
}
