using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace DynamicIsland.Helpers
{
    /// <summary>Vector weather icons. WPF draws color emoji as flat black shapes, invisible on the island.</summary>
    public static class WeatherIcon
    {
        private static readonly Brush Sun = Solid(0xFF, 0xD6, 0x0A), Cloud = Solid(0xE5, 0xE5, 0xEA), Dark = Solid(0x9A, 0x9A, 0xA2),
                                      Rain = Solid(0x64, 0xB5, 0xFF);
        private static readonly Geometry CloudShape = Geometry.Parse("M13,36 A9,9 0 0 1 13,18 A12,12 0 0 1 36,16 A10,10 0 0 1 36,36 Z");

        private static Brush Solid(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static Pen Line(Brush brush, double width) => new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        /// <param name="code">WMO weather code; -1 when there is no data.</param>
        public static ImageSource Create(int code)
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(System.Windows.Media.Brushes.Transparent, null, new Rect(0, 0, 48, 48));
                switch (code)
                {
                    case 0:
                        DrawSun(dc, new Point(24, 24), 9);
                        break;
                    case 1: case 2:
                        DrawSun(dc, new Point(33, 15), 7);
                        dc.PushTransform(new TranslateTransform(-2, 5));
                        dc.DrawGeometry(Cloud, null, CloudShape);
                        dc.Pop();
                        break;
                    case 45: case 48:
                        for (int i = 0; i < 4; i++)
                            dc.DrawLine(Line(i % 2 == 0 ? Cloud : Dark, 3), new Point(i % 2 == 0 ? 8 : 13, 13 + i * 7), new Point(i % 2 == 0 ? 36 : 41, 13 + i * 7));
                        break;
                    case -1:
                        dc.DrawGeometry(Dark, null, CloudShape);
                        break;
                    default:
                        bool snow = code is >= 71 and <= 77 or 85 or 86, storm = code >= 95, wet = code >= 51;
                        if (wet) dc.PushTransform(new TranslateTransform(0, -5));
                        dc.DrawGeometry(storm ? Dark : Cloud, null, CloudShape);
                        if (wet) dc.Pop();
                        if (storm)
                            dc.DrawGeometry(Sun, null, Geometry.Parse("M26,28 L18,38 L24,38 L21,46 L31,35 L25,35 Z"));
                        else if (snow)
                            foreach (var p in new[] { new Point(15, 37), new Point(24, 41), new Point(33, 37) }) dc.DrawEllipse(Cloud, null, p, 2.2, 2.2);
                        else if (wet)
                            foreach (int x in new[] { 16, 25, 34 }) dc.DrawLine(Line(Rain, 2.6), new Point(x, 35), new Point(x - 3, 42));
                        break;
                }
            }
            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }

        private static void DrawSun(DrawingContext dc, Point center, double radius)
        {
            dc.DrawEllipse(Sun, null, center, radius, radius);
            var pen = Line(Sun, 2.6);
            for (int i = 0; i < 8; i++)
            {
                double a = i * System.Math.PI / 4, c = System.Math.Cos(a), s = System.Math.Sin(a);
                dc.DrawLine(pen, new Point(center.X + c * (radius + 4), center.Y + s * (radius + 4)), new Point(center.X + c * (radius + 7), center.Y + s * (radius + 7)));
            }
        }
    }
}
