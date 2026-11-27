using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace FanTaskbar
{
    internal struct Spring1D
    {
        public double Value;
        public double Velocity;
        public double Target;

        public void Step(double dt, double stiffness, double damping)
        {
            double force = (Target - Value) * stiffness;
            double accel = force - Velocity * damping;
            Velocity += accel * dt;
            Value += Velocity * dt;
        }

        public bool IsSettled(double posEps = 0.25, double velEps = 0.5)
        {
            return Math.Abs(Target - Value) < posEps && Math.Abs(Velocity) < velEps;
        }
    }

    internal class FanNodeVisual
    {
        public FanItem Item;
        public int Index;

        public Canvas RootContainer;
        public Grid IconHost;
        public Border LabelPill;
        public TextBlock LabelText;
        public Border RunningIndicator;
        public Border CountBadge;

        public TranslateTransform PosTransform;
        public ScaleTransform PopScaleTransform;
        public RotateTransform TiltTransform;
        public ScaleTransform HoverScaleTransform;
        public TranslateTransform LabelOffsetTransform;

        public Spring1D X;
        public Spring1D Y;
        public Spring1D PopScale;
        public Spring1D Opacity;
        public Spring1D Rotation;
        public Spring1D HoverScale;

        public double StaggerDelay;
        public bool IsHovered;
        public bool LabelsOnLeft;
        public double IconSize;
    }

    public class FanWindow : Window
    {
        private readonly Canvas _canvas;
        private readonly List<FanNodeVisual> _nodes = new List<FanNodeVisual>();
        private List<FanItem> _items = new List<FanItem>();
        private AppConfig _config;
        private string _currentGroupKey = string.Empty;

        private bool _isOpen;
        private bool _isCollapsing;
        private bool _isAnimating;
        private bool _isContextMenuOpen;
        private double _anchorX;
        private double _anchorY;

        private Border _windowListPopup;
        private FanNodeVisual _windowListOwner;

        private readonly Stopwatch _clock = new Stopwatch();
        private double _lastFrameTime;
        private double _animStartTime;
        private DateTime _openedUtc = DateTime.MinValue;
        private DateTime _lastDeactivateCollapseUtc = DateTime.MinValue;
        private string _lastDeactivateCollapseGroup = string.Empty;

        private static readonly SolidColorBrush PillBgNormal = FreezeBrush(Color.FromArgb(204, 22, 24, 30));
        private static readonly SolidColorBrush PillBgHover = FreezeBrush(Color.FromArgb(240, 36, 40, 52));
        private static readonly SolidColorBrush PillBorderNormal = FreezeBrush(Color.FromArgb(52, 255, 255, 255));
        private static readonly SolidColorBrush PillBorderHover = FreezeBrush(Color.FromArgb(132, 255, 255, 255));
        private static readonly SolidColorBrush LabelTextNormal = FreezeBrush(Color.FromArgb(242, 248, 250, 252));
        private static readonly SolidColorBrush LabelTextHover = FreezeBrush(Color.FromArgb(255, 255, 255, 255));
        private static readonly SolidColorBrush ActiveIndicatorBrush = FreezeBrush(Color.FromRgb(56, 189, 248));
        private static readonly SolidColorBrush RunningIndicatorBrush = FreezeBrush(Color.FromArgb(220, 226, 232, 240));
        private static readonly SolidColorBrush BadgeBgBrush = FreezeBrush(Color.FromArgb(235, 37, 99, 235));
        private static readonly SolidColorBrush PopupBgBrush = FreezeBrush(Color.FromArgb(236, 20, 22, 28));
        private static readonly SolidColorBrush RowHoverBrush = FreezeBrush(Color.FromArgb(46, 255, 255, 255));
        private static readonly SolidColorBrush CloseHoverBrush = FreezeBrush(Color.FromArgb(220, 232, 17, 35));

        public bool IsFanOpen
        {
            get { return _isOpen && !_isCollapsing; }
        }

        public string CurrentGroupKey
        {
            get { return _currentGroupKey; }
        }

        public FanWindow(AppConfig config)
        {
            _config = config;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = true;

            _canvas = new Canvas
            {
                Background = Brushes.Transparent,
                ClipToBounds = false
            };
            Content = _canvas;

            MouseLeftButtonDown += OnBackdropMouseDown;
            MouseRightButtonDown += OnBackdropMouseDown;
            KeyDown += OnWindowKeyDown;
            Deactivated += OnWindowDeactivated;
        }

        private static SolidColorBrush FreezeBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public void UpdateData(AppConfig config, List<FanItem> items, string groupKey = "")
        {
            _config = config;
            _items = items ?? new List<FanItem>();
            _currentGroupKey = groupKey ?? string.Empty;
        }

        public void ToggleAtScreenPoint(int screenPxX, int screenPxY, string groupKey = null)
        {
            string requestedKey = groupKey ?? string.Empty;
            if (_isOpen && !_isCollapsing && string.Equals(_currentGroupKey, requestedKey, StringComparison.OrdinalIgnoreCase))
            {
                Collapse();
                return;
            }
            OpenAtScreenPoint(screenPxX, screenPxY);
        }

        public void OpenAtScreenPoint(int screenPxX, int screenPxY)
        {
            // Snapshot running taskbar windows BEFORE our window activates & takes foreground
            IntPtr myHwnd = new WindowInteropHelper(this).Handle;
            var allWindows = WindowTracker.CaptureTaskbarWindows(myHwnd);
            foreach (var item in _items)
            {
                item.RunningWindows = WindowTracker.MatchWindowsForItem(item, allWindows);
            }

            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(screenPxX, screenPxY));
            var workPx = screen.WorkingArea;
            var boundsPx = screen.Bounds;

            double dpiX = 1.0, dpiY = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source != null && source.CompositionTarget != null)
            {
                dpiX = source.CompositionTarget.TransformToDevice.M11;
                dpiY = source.CompositionTarget.TransformToDevice.M22;
            }
            else
            {
                using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                {
                    dpiX = g.DpiX / 96.0;
                    dpiY = g.DpiY / 96.0;
                }
            }

            Left = workPx.Left / dpiX;
            Top = workPx.Top / dpiY;
            Width = workPx.Width / dpiX;
            Height = workPx.Height / dpiY;

            double cursorLocalX = (screenPxX - workPx.Left) / dpiX;
            double cursorLocalY = (screenPxY - workPx.Top) / dpiY;

            bool taskbarOnTop = workPx.Top > boundsPx.Top;
            double anchorX = Math.Max(48, Math.Min(Width - 48, cursorLocalX));
            double anchorY = taskbarOnTop ? 14 : (Height - 10);

            if (!taskbarOnTop && cursorLocalY > Height - 120)
            {
                anchorY = Height - 8;
            }

            _anchorX = anchorX;
            _anchorY = anchorY;

            HideWindowListPopup();
            BuildFanNodes(taskbarOnTop);

            _isOpen = true;
            _isCollapsing = false;
            _isContextMenuOpen = false;
            _openedUtc = DateTime.UtcNow;

            if (!IsVisible)
                Show();
            Activate();
            Focus();

            StartAnimationLoop();
        }

        public bool WasRecentlyCollapsedByDeactivate(string groupKey, double windowMs = 550)
        {
            if (_lastDeactivateCollapseUtc == DateTime.MinValue)
                return false;

            if (!string.Equals(_lastDeactivateCollapseGroup, groupKey ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                return false;

            if ((DateTime.UtcNow - _lastDeactivateCollapseUtc).TotalMilliseconds <= windowMs)
            {
                // Consume this suppression once so the next deliberate click opens immediately
                _lastDeactivateCollapseUtc = DateTime.MinValue;
                return true;
            }
            return false;
        }

        public void Collapse(bool fromDeactivate = false)
        {
            if (!_isOpen || _isCollapsing)
                return;

            if (fromDeactivate)
            {
                _lastDeactivateCollapseUtc = DateTime.UtcNow;
                _lastDeactivateCollapseGroup = _currentGroupKey ?? string.Empty;
            }
            else
            {
                _lastDeactivateCollapseUtc = DateTime.MinValue;
            }

            HideWindowListPopup();
            _isCollapsing = true;
            _animStartTime = _clock.Elapsed.TotalSeconds;

            foreach (var node in _nodes)
            {
                node.X.Target = _anchorX;
                node.Y.Target = _anchorY;
                node.PopScale.Target = 0.22;
                node.Opacity.Target = 0.0;
                node.Rotation.Target = 0.0;
                node.HoverScale.Target = 1.0;
                node.IsHovered = false;
                node.StaggerDelay = 0;
            }

            StartAnimationLoop();
        }

        private void BuildFanNodes(bool expandDownward)
        {
            _canvas.Children.Clear();
            _nodes.Clear();

            if (_items == null || _items.Count == 0)
                return;

            var app = _config.Appearance ?? new AppearanceConfig();
            double iconSize = app.IconSize;
            double spacing = app.ItemSpacing;
            double radius = app.ArcRadius;
            int count = _items.Count;

            double availableHeight = Math.Max(200, Height - 80);
            if (count * spacing > availableHeight)
            {
                spacing = Math.Max(46, availableHeight / count);
                iconSize = Math.Min(iconSize, spacing - 10);
            }

            bool labelsOnLeft = _anchorX >= 270 || (_anchorX >= Width - _anchorX);
            double curveDir = labelsOnLeft ? 1.0 : -1.0;
            double verticalDir = expandDownward ? 1.0 : -1.0;

            double angleStep = spacing / radius;
            double maxTotalAngle = 0.42;
            if (count * angleStep > maxTotalAngle)
            {
                angleStep = maxTotalAngle / Math.Max(1, count);
                radius = spacing / angleStep;
            }

            double baseOffset = iconSize * 0.72 + 12;

            for (int i = 0; i < count; i++)
            {
                var item = _items[i];

                double theta = (i + 0.65) * angleStep;
                double targetX = _anchorX + curveDir * radius * (1.0 - Math.Cos(theta));
                double targetY = _anchorY + verticalDir * (baseOffset + radius * Math.Sin(theta) - (0.65 * spacing));

                double tiltDeg = curveDir * (theta * 180.0 / Math.PI) * 0.52 * (expandDownward ? -1.0 : 1.0);

                var node = CreateNodeVisual(item, i, iconSize, labelsOnLeft);

                node.X = new Spring1D { Value = _anchorX, Velocity = 0, Target = targetX };
                node.Y = new Spring1D { Value = _anchorY, Velocity = 0, Target = targetY };
                node.PopScale = new Spring1D { Value = 0.25, Velocity = 0, Target = 1.0 };
                node.Opacity = new Spring1D { Value = 0.0, Velocity = 0, Target = 1.0 };
                node.Rotation = new Spring1D { Value = 0.0, Velocity = 0, Target = tiltDeg };
                node.HoverScale = new Spring1D { Value = 1.0, Velocity = 0, Target = 1.0 };
                node.StaggerDelay = i * 0.020;

                ApplyNodeTransform(node);
                _nodes.Add(node);
                Panel.SetZIndex(node.RootContainer, i + 1);
                _canvas.Children.Add(node.RootContainer);
            }
        }

        private FanNodeVisual CreateNodeVisual(FanItem item, int index, double iconSize, bool labelsOnLeft)
        {
            var node = new FanNodeVisual
            {
                Item = item,
                Index = index,
                LabelsOnLeft = labelsOnLeft,
                IconSize = iconSize
            };

            var root = new Canvas
            {
                Width = 0,
                Height = 0,
                Opacity = 0,
                Cursor = Cursors.Hand
            };

            node.PosTransform = new TranslateTransform();
            node.PopScaleTransform = new ScaleTransform(0.25, 0.25);

            var rootGroup = new TransformGroup();
            rootGroup.Children.Add(node.PopScaleTransform);
            rootGroup.Children.Add(node.PosTransform);
            root.RenderTransform = rootGroup;

            // Icon container centered at (0, 0) of root
            var iconHost = new Grid
            {
                Width = iconSize,
                Height = iconSize,
                Background = Brushes.Transparent,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            Canvas.SetLeft(iconHost, -iconSize / 2.0);
            Canvas.SetTop(iconHost, -iconSize / 2.0);

            node.HoverScaleTransform = new ScaleTransform(1.0, 1.0);
            node.TiltTransform = new RotateTransform(0.0);
            var iconGroup = new TransformGroup();
            iconGroup.Children.Add(node.HoverScaleTransform);
            iconGroup.Children.Add(node.TiltTransform);
            iconHost.RenderTransform = iconGroup;

            var img = new Image
            {
                Source = item.Icon,
                Width = iconSize,
                Height = iconSize,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            iconHost.Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 14,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = 0.48
            };
            iconHost.Children.Add(img);

            // Windows 11-style running indicator below the icon
            int runCount = item.RunningWindows != null ? item.RunningWindows.Count : 0;
            if (runCount > 0)
            {
                bool isFg = item.RunningWindows.Any(w => w.IsForeground && !w.IsMinimized);
                var indicator = new Border
                {
                    Width = isFg ? 18 : 8,
                    Height = 3.5,
                    CornerRadius = new CornerRadius(2),
                    Background = isFg ? ActiveIndicatorBrush : RunningIndicatorBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, -6)
                };
                iconHost.Children.Add(indicator);
                node.RunningIndicator = indicator;

                if (runCount > 1)
                {
                    var badge = new Border
                    {
                        Background = BadgeBgBrush,
                        BorderBrush = PillBorderHover,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(5, 0, 5, 0),
                        Height = 16,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, -3, -3, 0),
                        Child = new TextBlock
                        {
                            Text = runCount.ToString(),
                            Foreground = Brushes.White,
                            FontSize = 10,
                            FontWeight = FontWeights.Bold,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    iconHost.Children.Add(badge);
                    node.CountBadge = badge;
                }
            }

            // Translucent Pill Label beside the icon
            var labelText = new TextBlock
            {
                Text = item.Name,
                Foreground = LabelTextNormal,
                FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"),
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 220,
                VerticalAlignment = VerticalAlignment.Center
            };

            var labelPill = new Border
            {
                Background = PillBgNormal,
                BorderBrush = PillBorderNormal,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 5, 12, 5),
                Child = labelText,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 12,
                    ShadowDepth = 3,
                    Direction = 270,
                    Opacity = 0.42
                }
            };

            labelPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size pillSize = labelPill.DesiredSize;
            double gap = 14;

            if (labelsOnLeft)
            {
                Canvas.SetLeft(labelPill, -(iconSize / 2.0) - gap - pillSize.Width);
            }
            else
            {
                Canvas.SetLeft(labelPill, (iconSize / 2.0) + gap);
            }
            Canvas.SetTop(labelPill, -pillSize.Height / 2.0);

            node.LabelOffsetTransform = new TranslateTransform(0, 0);
            labelPill.RenderTransform = node.LabelOffsetTransform;

            // Taskbar-compatible mouse interactions on both icon and pill label
            MouseEventHandler onEnter = (s, e) => SetNodeHover(node, true);
            MouseEventHandler onLeave = (s, e) => SetNodeHover(node, false);

            MouseButtonEventHandler onMouseDown = (s, e) =>
            {
                e.Handled = true;
                if (e.ChangedButton == MouseButton.Middle)
                {
                    // Middle-click: always launch a new instance (native Windows taskbar behavior)
                    Collapse();
                    item.Launch(false);
                }
                else if (e.ChangedButton == MouseButton.Right)
                {
                    ShowTaskbarContextMenu(node);
                }
            };

            MouseButtonEventHandler onLeftUp = (s, e) =>
            {
                e.Handled = true;
                HandlePrimaryClick(node);
            };

            iconHost.MouseEnter += onEnter;
            iconHost.MouseLeave += onLeave;
            iconHost.MouseDown += onMouseDown;
            iconHost.MouseLeftButtonUp += onLeftUp;

            labelPill.MouseEnter += onEnter;
            labelPill.MouseLeave += onLeave;
            labelPill.MouseDown += onMouseDown;
            labelPill.MouseLeftButtonUp += onLeftUp;

            root.Children.Add(labelPill);
            root.Children.Add(iconHost);

            node.RootContainer = root;
            node.IconHost = iconHost;
            node.LabelPill = labelPill;
            node.LabelText = labelText;

            return node;
        }

        private void HandlePrimaryClick(FanNodeVisual node)
        {
            var item = node.Item;
            bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (shiftHeld || item.IsMoreFolderItem || item.RunningWindows == null || item.RunningWindows.Count == 0)
            {
                Collapse();
                item.Launch(false);
                return;
            }

            if (item.RunningWindows.Count == 1)
            {
                var win = item.RunningWindows[0];
                Collapse();
                WindowTracker.ActivateOrMinimizeWindow(win);
                return;
            }

            // Multiple windows running: activate the first non-foreground window, or the first window
            var nextWin = item.RunningWindows.FirstOrDefault(w => !w.IsForeground) ?? item.RunningWindows[0];
            Collapse();
            WindowTracker.ActivateWindow(nextWin.Hwnd);
        }

        private void ShowTaskbarContextMenu(FanNodeVisual node)
        {
            var item = node.Item;
            var menu = new ContextMenu();

            // 1. Running windows quick switcher
            if (item.RunningWindows != null && item.RunningWindows.Count > 0)
            {
                foreach (var win in item.RunningWindows)
                {
                    var captured = win;
                    string title = captured.Title.Length > 34 ? captured.Title.Substring(0, 34) + "..." : captured.Title;
                    var switchMi = new MenuItem
                    {
                        Header = (captured.IsForeground ? "● " : "○ ") + title
                    };
                    switchMi.Click += (s, e) =>
                    {
                        Collapse();
                        WindowTracker.ActivateWindow(captured.Hwnd);
                    };
                    menu.Items.Add(switchMi);
                }
                menu.Items.Add(new Separator());
            }

            // 2. Open / Launch new window
            var launchMi = new MenuItem
            {
                Header = (item.RunningWindows != null && item.RunningWindows.Count > 0)
                    ? "打开新窗口 (Shift+点击 / 中键)"
                    : "打开 " + item.Name
            };
            launchMi.Click += (s, e) =>
            {
                Collapse();
                item.Launch(false);
            };
            menu.Items.Add(launchMi);

            if (!item.IsMoreFolderItem)
            {
                var adminMi = new MenuItem { Header = "以管理员身份运行" };
                adminMi.Click += (s, e) =>
                {
                    Collapse();
                    item.Launch(true);
                };
                menu.Items.Add(adminMi);

                var locMi = new MenuItem { Header = "打开文件所在位置" };
                locMi.Click += (s, e) =>
                {
                    Collapse();
                    item.OpenFileLocation();
                };
                menu.Items.Add(locMi);
            }

            // 3. Close window(s) if running
            if (item.RunningWindows != null && item.RunningWindows.Count > 0)
            {
                menu.Items.Add(new Separator());
                var closeMi = new MenuItem
                {
                    Header = item.RunningWindows.Count == 1
                        ? "关闭窗口"
                        : string.Format("关闭所有窗口 ({0})", item.RunningWindows.Count)
                };
                closeMi.Click += (s, e) =>
                {
                    foreach (var w in item.RunningWindows)
                        WindowTracker.CloseWindow(w.Hwnd);
                    Collapse();
                };
                menu.Items.Add(closeMi);
            }

            menu.Opened += (s, e) => { _isContextMenuOpen = true; };
            menu.Closed += (s, e) => { _isContextMenuOpen = false; };
            menu.PlacementTarget = node.IconHost;
            menu.IsOpen = true;
        }

        private void ShowWindowListPopup(FanNodeVisual node)
        {
            if (node == null || node.Item.RunningWindows == null || node.Item.RunningWindows.Count == 0)
            {
                HideWindowListPopup();
                return;
            }

            if (_windowListOwner == node && _windowListPopup != null)
                return;

            HideWindowListPopup();
            _windowListOwner = node;

            var stack = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var win in node.Item.RunningWindows)
            {
                var captured = win;
                var rowGrid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleBtn = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 5, 8, 5),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = captured.Title,
                        Foreground = LabelTextHover,
                        FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"),
                        FontSize = 12,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 210
                    }
                };
                titleBtn.MouseEnter += (s, e) => titleBtn.Background = RowHoverBrush;
                titleBtn.MouseLeave += (s, e) => titleBtn.Background = Brushes.Transparent;
                titleBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                titleBtn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    Collapse();
                    WindowTracker.ActivateWindow(captured.Hwnd);
                };
                Grid.SetColumn(titleBtn, 0);

                var closeBtn = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(6),
                    Background = Brushes.Transparent,
                    Margin = new Thickness(4, 0, 0, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = "关闭此窗口",
                    Child = new TextBlock
                    {
                        Text = "×",
                        Foreground = LabelTextNormal,
                        FontSize = 14,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                closeBtn.MouseEnter += (s, e) => closeBtn.Background = CloseHoverBrush;
                closeBtn.MouseLeave += (s, e) => closeBtn.Background = Brushes.Transparent;
                closeBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                closeBtn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    WindowTracker.CloseWindow(captured.Hwnd);
                    node.Item.RunningWindows.Remove(captured);
                    if (node.Item.RunningWindows.Count == 0)
                    {
                        if (node.RunningIndicator != null) node.RunningIndicator.Visibility = Visibility.Collapsed;
                        if (node.CountBadge != null) node.CountBadge.Visibility = Visibility.Collapsed;
                        node.LabelText.Text = node.Item.Name;
                        HideWindowListPopup();
                    }
                    else
                    {
                        _windowListOwner = null;
                        ShowWindowListPopup(node);
                    }
                };
                Grid.SetColumn(closeBtn, 1);

                rowGrid.Children.Add(titleBtn);
                rowGrid.Children.Add(closeBtn);
                stack.Children.Add(rowGrid);
            }

            var popup = new Border
            {
                Background = PopupBgBrush,
                BorderBrush = PillBorderHover,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6),
                Child = stack,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 18,
                    ShadowDepth = 5,
                    Direction = 270,
                    Opacity = 0.55
                }
            };

            popup.MouseDown += (s, e) => { e.Handled = true; };
            popup.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size sz = popup.DesiredSize;

            // Place popup on the opposite side of the icon from the label (or nicely aligned if near edge)
            double xPos = node.LabelsOnLeft
                ? (node.X.Target + node.IconSize * 0.5 + 16)
                : (node.X.Target - node.IconSize * 0.5 - 16 - sz.Width);

            if (xPos + sz.Width > Width - 12)
                xPos = Math.Max(12, node.X.Target - node.IconSize * 0.5 - 16 - sz.Width);
            if (xPos < 12)
                xPos = Math.Min(Width - sz.Width - 12, node.X.Target + node.IconSize * 0.5 + 16);

            double yPos = Math.Max(12, Math.Min(Height - sz.Height - 12, node.Y.Target - sz.Height * 0.5));

            Canvas.SetLeft(popup, xPos);
            Canvas.SetTop(popup, yPos);
            Panel.SetZIndex(popup, 2000);

            _windowListPopup = popup;
            _canvas.Children.Add(popup);
        }

        private void HideWindowListPopup()
        {
            if (_windowListPopup != null)
            {
                _canvas.Children.Remove(_windowListPopup);
                _windowListPopup = null;
            }
            _windowListOwner = null;
        }

        private void SetNodeHover(FanNodeVisual node, bool hovered)
        {
            if (_isCollapsing)
                return;

            if (node.IsHovered == hovered)
                return;

            node.IsHovered = hovered;
            double hoverScale = (_config.Appearance != null) ? _config.Appearance.HoverScale : 1.22;
            node.HoverScale.Target = hovered ? hoverScale : 1.0;

            node.LabelPill.Background = hovered ? PillBgHover : PillBgNormal;
            node.LabelPill.BorderBrush = hovered ? PillBorderHover : PillBorderNormal;
            node.LabelText.Foreground = hovered ? LabelTextHover : LabelTextNormal;

            Panel.SetZIndex(node.RootContainer, hovered ? 1000 : (node.Index + 1));

            if (hovered)
            {
                if (node.Item.RunningWindows != null && node.Item.RunningWindows.Count > 0)
                    ShowWindowListPopup(node);
                else
                    HideWindowListPopup();
            }

            StartAnimationLoop();
        }

        private void StartAnimationLoop()
        {
            if (!_clock.IsRunning)
                _clock.Start();

            if (!_isAnimating)
            {
                _isAnimating = true;
                _lastFrameTime = _clock.Elapsed.TotalSeconds;
                if (!_isCollapsing)
                    _animStartTime = _lastFrameTime;
                CompositionTarget.Rendering += OnRenderFrame;
            }
        }

        private void StopAnimationLoop()
        {
            if (_isAnimating)
            {
                _isAnimating = false;
                CompositionTarget.Rendering -= OnRenderFrame;
            }
        }

        private void OnRenderFrame(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double dt = now - _lastFrameTime;
            _lastFrameTime = now;

            if (dt <= 0) return;
            if (dt > 0.033) dt = 0.033;

            double elapsed = now - _animStartTime;
            bool anyActive = false;

            double posStiff = _isCollapsing ? 680.0 : 390.0;
            double posDamp = _isCollapsing ? 42.0 : 24.5;
            double scaleStiff = _isCollapsing ? 650.0 : 420.0;
            double scaleDamp = _isCollapsing ? 40.0 : 23.0;
            double hoverStiff = 520.0;
            double hoverDamp = 28.0;

            foreach (var node in _nodes)
            {
                if (!_isCollapsing && elapsed < node.StaggerDelay)
                {
                    anyActive = true;
                    continue;
                }

                node.X.Step(dt, posStiff, posDamp);
                node.Y.Step(dt, posStiff, posDamp);
                node.PopScale.Step(dt, scaleStiff, scaleDamp);
                node.Opacity.Step(dt, _isCollapsing ? 580.0 : 360.0, _isCollapsing ? 38.0 : 28.0);
                node.Rotation.Step(dt, posStiff, posDamp);
                node.HoverScale.Step(dt, hoverStiff, hoverDamp);

                ApplyNodeTransform(node);

                if (!node.X.IsSettled(0.2, 0.5) ||
                    !node.Y.IsSettled(0.2, 0.5) ||
                    !node.PopScale.IsSettled(0.004, 0.02) ||
                    !node.Opacity.IsSettled(0.01, 0.04) ||
                    !node.Rotation.IsSettled(0.1, 0.4) ||
                    !node.HoverScale.IsSettled(0.003, 0.02))
                {
                    anyActive = true;
                }
            }

            if (_isCollapsing)
            {
                bool almostGone = true;
                foreach (var node in _nodes)
                {
                    if (node.Opacity.Value > 0.04)
                    {
                        almostGone = false;
                        break;
                    }
                }
                if (almostGone || !anyActive)
                {
                    StopAnimationLoop();
                    _isOpen = false;
                    _isCollapsing = false;
                    Hide();
                }
            }
            else if (!anyActive)
            {
                StopAnimationLoop();
            }
        }

        private static void ApplyNodeTransform(FanNodeVisual node)
        {
            node.PosTransform.X = node.X.Value;
            node.PosTransform.Y = node.Y.Value;

            double pop = Math.Max(0.05, node.PopScale.Value);
            node.PopScaleTransform.ScaleX = pop;
            node.PopScaleTransform.ScaleY = pop;

            double hover = Math.Max(0.5, node.HoverScale.Value);
            node.HoverScaleTransform.ScaleX = hover;
            node.HoverScaleTransform.ScaleY = hover;

            double hoverProgress = Math.Max(0.0, Math.Min(1.0, (hover - 1.0) / 0.22));
            node.TiltTransform.Angle = node.Rotation.Value * (1.0 - 0.55 * hoverProgress);
            node.LabelOffsetTransform.X = (node.LabelsOnLeft ? -1.0 : 1.0) * (6.0 * hoverProgress);

            double opacity = Math.Max(0.0, Math.Min(1.0, node.Opacity.Value));
            node.RootContainer.Opacity = opacity;
        }

        private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
        {
            Collapse();
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Collapse();
            }
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            if (_isContextMenuOpen)
                return;

            if ((DateTime.UtcNow - _openedUtc).TotalMilliseconds < 180)
                return;

            Collapse(true);
        }
    }
}
