// Generated from src/assets/icon.svg.
using System.Windows;
using System.Windows.Media;
namespace WSLBox
{
    internal static class IconArtwork
    {
        public static void Draw(DrawingContext context)
        {
            context.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#bf9145")), null, Geometry.Parse("M3 14 V9 Q3 6.5 5.5 6.5 H11.4 Q12.2 6.5 12.8 7.1 L15.7 10 V14 Z"));
            context.DrawRoundedRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#bf9145")), null, new Rect(3,10,26,17), 3, 3);
            context.DrawRoundedRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#e3b961")), null, new Rect(4,11,24,15), 2, 2);
            context.DrawRoundedRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#f1cd7d")), null, new Rect(5,12,22,13), 1, 1);
            context.DrawRoundedRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#168de2")), null, new Rect(6,14.85,3.3,3.3), .15, .15);
            context.DrawRoundedRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#168de2")), null, new Rect(10,14.85,3.3,3.3), .15, .15);
            context.DrawRoundedRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#168de2")), null, new Rect(6,18.85,3.3,3.3), .15, .15);
            context.DrawRoundedRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#168de2")), null, new Rect(10,18.85,3.3,3.3), .15, .15);
            context.DrawGeometry(null, new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#536b7b")),.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, Geometry.Parse("M14.5 18.5 H18.5 M17.15 17.15 L18.5 18.5 17.15 19.85"));
            DrawLinux(context);
        }

        internal static void DrawLinux(DrawingContext context)
        {
            context.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#222831")), null, Geometry.Parse("M21.220628 16.295 C21.031628 15.287 21.346628 13.901 22.795628 13.901 C24.307628 13.901 24.559628 15.224 24.370628 16.358 C25.063628 17.681 26.008628 19.697 25.252628 21.65 C24.811628 22.784 20.842628 22.784 20.275628 21.65 C19.582628 20.327 20.653628 17.555 21.220628 16.295 Z"));
            context.DrawGeometry(null, new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#222831")),0.756) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Geometry.Parse("M20.968628 18.815 Q19.834628 20.012 20.023628 21.209 M24.874628 18.626 Q25.945628 19.571 25.630628 21.02"));
            context.DrawEllipse(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#fffdf5")), null, new Point(22.795628,19.508), 1.953, 2.709);
            context.DrawEllipse(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#fffdf5")), null, new Point(22.102628,15.917), 0.504, 0.693);
            context.DrawEllipse(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#fffdf5")), null, new Point(23.425628,15.917), 0.504, 0.693);
            context.DrawEllipse(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#222831")), null, new Point(22.228628,16.043), 0.1764, 0.3024);
            context.DrawEllipse(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#222831")), null, new Point(23.299628,16.043), 0.1764, 0.3024);
            context.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#f3a72e")), null, Geometry.Parse("M21.850628 16.799 L22.795628 17.429 23.740628 16.799 22.795628 16.421 Z"));
            context.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#f3a72e")), null, Geometry.Parse("M22.165628 21.902 Q21.220628 21.524 20.338628 22.406 Q20.023628 22.91 20.779628 23.099 L22.480628 22.847 Z M23.299628 21.902 Q24.370628 21.524 25.252628 22.406 Q25.630628 22.91 24.811628 23.099 L23.110628 22.847 Z"));
        }
    }
}
