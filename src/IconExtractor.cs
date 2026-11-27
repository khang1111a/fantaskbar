using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FanTaskbar
{
    public static class IconExtractor
    {
        [Flags]
        private enum SIIGBF : uint
        {
            SIIGBF_RESIZETOFIT = 0x00000000,
            SIIGBF_BIGGERSIZEOK = 0x00000001,
            SIIGBF_MEMORYONLY = 0x00000002,
            SIIGBF_ICONONLY = 0x00000004,
            SIIGBF_THUMBNAILONLY = 0x00000008,
            SIIGBF_INCACHEONLY = 0x00000010,
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage([In, MarshalAs(UnmanagedType.Struct)] SIZE size, [In] SIIGBF flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            [In] IntPtr pbc,
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [Out, MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        private static readonly Guid IID_IShellItemImageFactory = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");

        public static ImageSource ExtractHighResIcon(string path, int pixelSize = 128)
        {
            if (string.IsNullOrWhiteSpace(path))
                return CreateFallbackIcon(pixelSize);

            string resolved = Environment.ExpandEnvironmentVariables(path);

            // If a direct image file (.png, .jpg, .ico) was provided as custom icon
            string ext = Path.GetExtension(resolved).ToLowerInvariant();
            if ((ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".ico") && File.Exists(resolved))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = pixelSize;
                    bmp.UriSource = new Uri(resolved, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
                catch { }
            }

            // Use Windows Shell IShellItemImageFactory for crisp high-DPI icons (works for .lnk, .exe, .url, folders, etc.)
            IntPtr hBitmap = IntPtr.Zero;
            try
            {
                IShellItemImageFactory factory;
                int hr = SHCreateItemFromParsingName(resolved, IntPtr.Zero, IID_IShellItemImageFactory, out factory);
                if (hr == 0 && factory != null)
                {
                    try
                    {
                        var size = new SIZE { cx = pixelSize, cy = pixelSize };
                        hr = factory.GetImage(size, SIIGBF.SIIGBF_ICONONLY | SIIGBF.SIIGBF_BIGGERSIZEOK, out hBitmap);
                        if (hr != 0 || hBitmap == IntPtr.Zero)
                        {
                            hr = factory.GetImage(size, SIIGBF.SIIGBF_RESIZETOFIT, out hBitmap);
                        }

                        if (hr == 0 && hBitmap != IntPtr.Zero)
                        {
                            var source = Imaging.CreateBitmapSourceFromHBitmap(
                                hBitmap,
                                IntPtr.Zero,
                                Int32Rect.Empty,
                                BitmapSizeOptions.FromWidthAndHeight(pixelSize, pixelSize));
                            source.Freeze();
                            return source;
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(factory);
                    }
                }
            }
            catch
            {
                // Fall through to legacy icon extraction
            }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                    DeleteObject(hBitmap);
            }

            // Fallback: System.Drawing.Icon.ExtractAssociatedIcon
            try
            {
                if (File.Exists(resolved))
                {
                    using (Icon ico = Icon.ExtractAssociatedIcon(resolved))
                    {
                        if (ico != null)
                        {
                            var source = Imaging.CreateBitmapSourceFromHIcon(
                                ico.Handle,
                                Int32Rect.Empty,
                                BitmapSizeOptions.FromWidthAndHeight(pixelSize, pixelSize));
                            source.Freeze();
                            return source;
                        }
                    }
                }
            }
            catch { }

            return CreateFallbackIcon(pixelSize);
        }

        public static ImageSource CreateMoreFolderIcon(int pixelSize = 128)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                double s = pixelSize;
                var bg = new LinearGradientBrush(
                    System.Windows.Media.Color.FromRgb(82, 168, 255),
                    System.Windows.Media.Color.FromRgb(42, 114, 232),
                    90);
                var borderPen = new System.Windows.Media.Pen(
                    new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 255, 255, 255)), s * 0.025);
                dc.DrawRoundedRectangle(bg, borderPen, new Rect(s * 0.08, s * 0.08, s * 0.84, s * 0.84), s * 0.22, s * 0.22);

                var dotBrush = System.Windows.Media.Brushes.White;
                double r = s * 0.075;
                double cy = s * 0.5;
                dc.DrawEllipse(dotBrush, null, new System.Windows.Point(s * 0.30, cy), r, r);
                dc.DrawEllipse(dotBrush, null, new System.Windows.Point(s * 0.50, cy), r, r);
                dc.DrawEllipse(dotBrush, null, new System.Windows.Point(s * 0.70, cy), r, r);
            }
            var rtb = new RenderTargetBitmap(pixelSize, pixelSize, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        private static ImageSource CreateFallbackIcon(int pixelSize)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                double s = pixelSize;
                var bg = new LinearGradientBrush(
                    System.Windows.Media.Color.FromRgb(96, 108, 128),
                    System.Windows.Media.Color.FromRgb(58, 66, 82),
                    90);
                dc.DrawRoundedRectangle(bg, null, new Rect(s * 0.1, s * 0.1, s * 0.8, s * 0.8), s * 0.2, s * 0.2);

                var pen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, s * 0.06);
                dc.DrawLine(pen, new System.Windows.Point(s * 0.35, s * 0.5), new System.Windows.Point(s * 0.65, s * 0.5));
                dc.DrawLine(pen, new System.Windows.Point(s * 0.5, s * 0.35), new System.Windows.Point(s * 0.5, s * 0.65));
            }
            var rtb = new RenderTargetBitmap(pixelSize, pixelSize, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }
}
