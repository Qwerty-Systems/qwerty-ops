using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KinectSuite.Core.Sharing
{
    /// <summary>
    /// Renders a small branded score card (game name, headline result, player, date) to a
    /// PNG file you can drop into a chat/social post - "Share your score" without needing
    /// any screenshot tool. Builds the visual entirely in code (a WPF <see cref="Border"/>
    /// tree, never shown on screen), then rasterizes it with
    /// <see cref="RenderTargetBitmap"/> - no image-editing dependency needed.
    /// </summary>
    public static class ScoreCardExporter
    {
        private const int Width = 900, Height = 500;

        /// <summary>Renders and saves a score card, returning the full path of the
        /// written PNG (under Pictures\KinectSuite) so the caller can show/open it.</summary>
        public static string Export(string gameName, string headline, string subtext, string playerName)
        {
            var visual = BuildVisual(gameName, headline, subtext, playerName);
            visual.Measure(new Size(Width, Height));
            visual.Arrange(new Rect(0, 0, Width, Height));

            var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "KinectSuite");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string safeGameName = string.Join("_", gameName.Split(Path.GetInvalidFileNameChars()));
            string path = Path.Combine(dir, $"{safeGameName}_{DateTime.Now:yyyyMMdd_HHmmss}.png");

            using (var stream = new FileStream(path, FileMode.Create))
                encoder.Save(stream);

            return path;
        }

        private static Border BuildVisual(string gameName, string headline, string subtext, string playerName)
        {
            var root = new Border
            {
                Width = Width,
                Height = Height,
                Background = new LinearGradientBrush(Color.FromRgb(0x14, 0x16, 0x1E), Color.FromRgb(0x24, 0x2A, 0x3A), 45),
            };

            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = "KINECT SUITE",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x5B, 0xC8, 0xE8)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 18),
            });
            stack.Children.Add(new TextBlock
            {
                Text = gameName,
                FontSize = 32,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            stack.Children.Add(new TextBlock
            {
                Text = headline,
                FontSize = 56,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 12),
            });
            stack.Children.Add(new TextBlock
            {
                Text = subtext,
                FontSize = 20,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA9, 0xB2, 0xC2)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 700,
                TextAlignment = TextAlignment.Center,
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{playerName} · {DateTime.Now:MMM d, yyyy}",
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(0x70, 0x78, 0x88)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 24, 0, 0),
            });

            root.Child = stack;
            return root;
        }
    }
}
