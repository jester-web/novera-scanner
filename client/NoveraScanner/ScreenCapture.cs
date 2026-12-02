using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoveraScanner
{
    /// <summary>Captures one consented frame of the primary display and encodes it in memory.</summary>
    internal static class ScreenCapture
    {
        private const int SmCxScreen = 0;
        private const int SmCyScreen = 1;
        private const uint SrcCopy = 0x00CC0020;
        private const uint CaptureBlt = 0x40000000;

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
            IntPtr source, int sourceX, int sourceY, uint operation);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        public static byte[] CapturePrimaryDisplayJpeg(int maxWidth, int maxHeight, int quality, out int outputWidth, out int outputHeight)
        {
            outputWidth = 0;
            outputHeight = 0;
            var width = GetSystemMetrics(SmCxScreen);
            var height = GetSystemMetrics(SmCyScreen);
            if (width <= 0 || height <= 0) return null;

            var screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            var memoryDc = IntPtr.Zero;
            var bitmap = IntPtr.Zero;
            var previous = IntPtr.Zero;
            try
            {
                memoryDc = CreateCompatibleDC(screenDc);
                if (memoryDc == IntPtr.Zero) return null;
                bitmap = CreateCompatibleBitmap(screenDc, width, height);
                if (bitmap == IntPtr.Zero) return null;
                previous = SelectObject(memoryDc, bitmap);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return null;
                if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, 0, 0, SrcCopy | CaptureBlt)) return null;

                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(width, height));
                source.Freeze();
                var scale = Math.Min(1d, Math.Min(
                    maxWidth > 0 ? (double)maxWidth / source.PixelWidth : 1d,
                    maxHeight > 0 ? (double)maxHeight / source.PixelHeight : 1d));
                if (scale < 1d)
                {
                    var resized = new TransformedBitmap(source, new ScaleTransform(scale, scale));
                    resized.Freeze();
                    source = resized;
                }

                var encoder = new JpegBitmapEncoder { QualityLevel = Math.Max(30, Math.Min(85, quality)) };
                encoder.Frames.Add(BitmapFrame.Create(source));
                using (var output = new MemoryStream())
                {
                    encoder.Save(output);
                    outputWidth = source.PixelWidth;
                    outputHeight = source.PixelHeight;
                    return output.ToArray();
                }
            }
            finally
            {
                if (previous != IntPtr.Zero && previous != new IntPtr(-1) && memoryDc != IntPtr.Zero)
                    SelectObject(memoryDc, previous);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }
}
