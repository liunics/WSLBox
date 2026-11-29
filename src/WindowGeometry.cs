using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Runtime.Serialization;

namespace WSLBox
{
    [DataContract]
    public sealed class SavedWindowBounds
    {
        [DataMember] public double Left;
        [DataMember] public double Top;
        [DataMember] public double Width;
        [DataMember] public double Height;
        public bool IsValid { get { return Finite(Left) && Finite(Top) && Finite(Width) && Finite(Height) && Width >= 280 && Height >= 180; } }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        public Rect Rectangle { get { return new Rect(Left, Top, Width, Height); } }
        public static SavedWindowBounds From(Rect value)
        { return new SavedWindowBounds { Left = value.Left, Top = value.Top, Width = value.Width, Height = value.Height }; }
    }
    internal enum PointerSnap { None, Maximize, Left, Right }
    [Flags]
    internal enum ScreenEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }
    internal enum GridLineStyle { Off, Solid, Dashed }

    internal sealed class IconGrid
    {
        public readonly double Cell, Gap;
        private double Step { get { return Cell + Gap; } }

        public IconGrid(int iconSize, string spacing)
        {
            Cell = Math.Max(74, iconSize + 44);
            Gap = spacing == "compact" ? 2 : spacing == "roomy" ? 16 : 8;
        }

        public double Extent(int count) { return count == 0 ? 0 : count * Step - Gap; }
        // A native window can round a WPF dimension to the nearest device pixel.
        public int Fit(double extent) { return Math.Max(0, (int)Math.Floor((extent + Gap + 0.5) / Step)); }
        public int Nearest(double extent) { return (int)Math.Round((extent + Gap) / Step, MidpointRounding.AwayFromZero); }
        public double Offset(int index) { return index * Step; }
        public int FitRows(double height) { return Math.Max(0, (int)Math.Floor((height + 0.5) / Step)); }
        public int NearestRows(double height) { return (int)Math.Round(height / Step, MidpointRounding.AwayFromZero); }
        public int CoverRows(double height) { return (int)Math.Ceiling(height / Step); }
    }

    internal sealed class IconGridPanel : Panel
    {
        internal static readonly DependencyProperty LineStyleProperty = DependencyProperty.RegisterAttached(
            "LineStyle", typeof(GridLineStyle), typeof(IconGridPanel),
            new FrameworkPropertyMetadata(GridLineStyle.Off, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        internal static readonly DependencyProperty GridProperty = DependencyProperty.Register(
            "Grid", typeof(IconGrid), typeof(IconGridPanel),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

        private IconGrid Grid { get { return (IconGrid)GetValue(GridProperty); } }
        private int Columns(double width)
        {
            return Double.IsPositiveInfinity(width) ? Math.Max(1, InternalChildren.Count) : Math.Max(1, Grid.Fit(width));
        }

        protected override Size MeasureOverride(Size available)
        {
            int columns = Columns(available.Width);
            var cell = new Size(Grid.Cell, Grid.Cell);
            foreach (UIElement child in InternalChildren) child.Measure(cell);
            int rows = (InternalChildren.Count + columns - 1) / columns;
            return new Size(Grid.Extent(Math.Min(columns, InternalChildren.Count)), Grid.Offset(rows));
        }

        protected override Size ArrangeOverride(Size size)
        {
            int columns = Columns(size.Width);
            double inset = GridInset(size.Width, columns);
            for (int i = 0; i < InternalChildren.Count; i++)
                InternalChildren[i].Arrange(new Rect(inset + Grid.Offset(i % columns), Grid.Offset(i / columns) + Grid.Gap / 2, Grid.Cell, Grid.Cell));
            return size;
        }

        protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
        {
            base.OnVisualChildrenChanged(visualAdded, visualRemoved);
            if ((GridLineStyle)GetValue(LineStyleProperty) != GridLineStyle.Off) InvalidateVisual();
        }

        private double GridInset(double width, int columns)
        {
            return Math.Max(0, (width - Grid.Extent(columns)) / 2);
        }

        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            var style = (GridLineStyle)GetValue(LineStyleProperty);
            int count = InternalChildren.Count;
            if (style == GridLineStyle.Off || count == 0) return;
            int columns = Columns(RenderSize.Width);
            int rows = (count - 1) / columns + 1;
            int lastRowColumns = (count - 1) % columns + 1;
            int widestRow = rows == 1 ? lastRowColumns : columns;
            double left = GridInset(RenderSize.Width, columns);
            Func<int, double> xAt = edge => edge == 0 ? left + .5 : edge == columns
                ? left + Grid.Extent(columns) - .5 : left + Grid.Offset(edge) - Grid.Gap / 2 + .5;
            // The bottom stroke lies inside the last complete row at a scroll boundary.
            Func<int, double> yAt = edge => edge == 0 ? .5 : Grid.Offset(edge) - .5;
            var lines = new StreamGeometry();
            using (StreamGeometryContext path = lines.Open())
            {
                for (int column = 0; column <= widestRow; column++)
                {
                    double x = xAt(column);
                    path.BeginFigure(new Point(x, yAt(0)), false, false);
                    path.LineTo(new Point(x, yAt(column <= lastRowColumns ? rows : rows - 1)), true, false);
                }
                for (int row = 0; row <= rows; row++)
                {
                    double y = yAt(row);
                    path.BeginFigure(new Point(xAt(0), y), false, false);
                    path.LineTo(new Point(xAt(row == rows ? lastRowColumns : widestRow), y), true, false);
                }
            }
            lines.Freeze();
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(64, 200, 214, 233)), 1)
                { DashStyle = style == GridLineStyle.Dashed ? DashStyles.Dash : DashStyles.Solid };
            pen.Freeze();
            drawing.DrawGeometry(null, pen, lines);
        }
    }

    internal sealed class IconGridViewport : Decorator
    {
        private IconGrid grid;

        internal void SetGrid(IconGrid value) { grid = value; InvalidateMeasure(); }

        private double WholeRows(double height)
        {
            if (grid == null || Double.IsPositiveInfinity(height)) return height;
            int rows = grid.FitRows(height);
            return rows == 0 ? height : Math.Min(height, grid.Offset(rows));
        }

        protected override Size MeasureOverride(Size available)
        {
            return base.MeasureOverride(new Size(available.Width, WholeRows(available.Height)));
        }

        protected override Size ArrangeOverride(Size size)
        {
            if (Child != null) Child.Arrange(new Rect(0, 0, size.Width, WholeRows(size.Height)));
            return size;
        }
    }

    internal static class WindowGeometry
    {
        public static ScreenEdges Contact(Rect window, Rect work)
        {
            const double tolerance = 1;
            ScreenEdges edges = ScreenEdges.None;
            if (Math.Abs(window.Left - work.Left) <= tolerance) edges |= ScreenEdges.Left;
            if (Math.Abs(window.Top - work.Top) <= tolerance) edges |= ScreenEdges.Top;
            if (Math.Abs(window.Right - work.Right) <= tolerance) edges |= ScreenEdges.Right;
            if (Math.Abs(window.Bottom - work.Bottom) <= tolerance) edges |= ScreenEdges.Bottom;
            return edges;
        }

        public static Rect PreserveContact(Rect window, Rect work, ScreenEdges edges)
        {
            if ((edges & ScreenEdges.Left) != 0) window.X = work.Left;
            else if ((edges & ScreenEdges.Right) != 0) window.X = work.Right - window.Width;
            if ((edges & ScreenEdges.Top) != 0) window.Y = work.Top;
            else if ((edges & ScreenEdges.Bottom) != 0) window.Y = work.Bottom - window.Height;
            return window;
        }

        public static Rect Contain(Rect window, Rect work)
        {
            double width = Math.Min(window.Width, work.Width);
            double height = Math.Min(window.Height, work.Height);
            return new Rect(Math.Max(work.Left, Math.Min(window.Left, work.Right - width)),
                Math.Max(work.Top, Math.Min(window.Top, work.Bottom - height)), width, height);
        }

        // All inputs are WPF device-independent coordinates. During a drag the
        // pointer stays attached to the same part of the restored caption.
        public static Rect Restore(Rect remembered, Rect work, Point? pointer, double ratio, double captionOffset)
        {
            // A valid saved window must retain its exact dimensions. Only
            // recover a smaller default when it no longer fits this monitor.
            double width = remembered.Width > work.Width ? Math.Min(460, work.Width) : remembered.Width;
            double height = remembered.Height > work.Height ? Math.Min(560, work.Height) : remembered.Height;
            width = Math.Max(280, width);
            height = Math.Max(180, height);
            double x = remembered.Left, y = remembered.Top;
            if (pointer.HasValue)
            {
                x = pointer.Value.X - width * Math.Max(0, Math.Min(1, ratio));
                y = pointer.Value.Y - Math.Max(0, Math.Min(37, captionOffset));
                // Keep the caption reachable, but don't push the window up just
                // because its bottom temporarily extends off-screen while moving.
                x = Math.Max(work.Left - width + 60, Math.Min(x, work.Right - 60));
                y = Math.Max(work.Top, Math.Min(y, work.Bottom - 34));
            }
            else
            {
                return Contain(new Rect(x, y, width, height), work);
            }
            return new Rect(x, y, width, height);
        }
        public static Rect TopCenterInWorkArea(Rect remembered, Rect work)
        {
            Rect fitted = Restore(remembered, work, null, 0, 0);
            return new Rect(work.Left + Math.Max(0, (work.Width - fitted.Width) / 2),
                work.Top, fitted.Width, fitted.Height);
        }

        public static Point Magnet(Point origin, Size size, Rect work, double threshold = 12)
        {
            double x = origin.X, y = origin.Y;
            double left = Math.Abs(x - work.Left), right = Math.Abs(x + size.Width - work.Right);
            double top = Math.Abs(y - work.Top), bottom = Math.Abs(y + size.Height - work.Bottom);
            if (Math.Min(left, right) <= threshold) x = left <= right ? work.Left : work.Right - size.Width;
            if (Math.Min(top, bottom) <= threshold) y = top <= bottom ? work.Top : work.Bottom - size.Height;
            return new Point(x, y);
        }
        public static Point Magnet(Point origin, Size size, Rect work, Rect[] peers, double threshold = 12)
        {
            Point edge = Magnet(origin, size, work, threshold);
            double x = edge.X, y = edge.Y;
            double bestX = Math.Min(Math.Abs(origin.X - work.Left), Math.Abs(origin.X + size.Width - work.Right));
            double bestY = Math.Min(Math.Abs(origin.Y - work.Top), Math.Abs(origin.Y + size.Height - work.Bottom));
            if (bestX > threshold) bestX = threshold + 1;
            if (bestY > threshold) bestY = threshold + 1;
            foreach (Rect peer in peers)
            {
                if (peer.IsEmpty || peer.Width <= 0 || peer.Height <= 0) continue;
                bool verticalOverlap = origin.Y <= peer.Bottom + threshold && origin.Y + size.Height >= peer.Top - threshold;
                if (verticalOverlap)
                {
                    Consider(origin.X, peer.Left - size.Width, threshold, ref x, ref bestX);
                    Consider(origin.X, peer.Right, threshold, ref x, ref bestX);
                }
                bool verticalContact = Math.Abs(origin.Y + size.Height - peer.Top) <= threshold || Math.Abs(origin.Y - peer.Bottom) <= threshold;
                if (verticalContact)
                {
                    Consider(origin.X, peer.Left, threshold, ref x, ref bestX);
                    Consider(origin.X, peer.Right - size.Width, threshold, ref x, ref bestX);
                }
            }
            // Resolve Y against the final X, so another peer cannot invalidate
            // an earlier choice merely by appearing later in the array.
            foreach (Rect peer in peers)
            {
                if (peer.IsEmpty || peer.Width <= 0 || peer.Height <= 0) continue;
                bool horizontalOverlap = x <= peer.Right + threshold && x + size.Width >= peer.Left - threshold;
                if (horizontalOverlap)
                {
                    Consider(origin.Y, peer.Top - size.Height, threshold, ref y, ref bestY);
                    Consider(origin.Y, peer.Bottom, threshold, ref y, ref bestY);
                }
                bool horizontalContact = Math.Abs(x + size.Width - peer.Left) <= threshold || Math.Abs(x - peer.Right) <= threshold;
                if (horizontalContact)
                {
                    Consider(origin.Y, peer.Top, threshold, ref y, ref bestY);
                    Consider(origin.Y, peer.Bottom - size.Height, threshold, ref y, ref bestY);
                }
            }
            return new Point(x, y);
        }
        private static void Consider(double original, double target, double threshold, ref double value, ref double nearest)
        {
            double distance = Math.Abs(original - target);
            if (distance <= threshold && distance < nearest) { value = target; nearest = distance; }
        }
        public static PointerSnap DetectPointerSnap(Point pointer, Rect screen, double threshold = 1)
        {
            if (pointer.Y <= screen.Top + threshold) return PointerSnap.Maximize;
            if (pointer.X <= screen.Left + threshold) return PointerSnap.Left;
            if (pointer.X >= screen.Right - threshold) return PointerSnap.Right;
            return PointerSnap.None;
        }
        public static Rect Half(Rect work, bool right)
        {
            double half = work.Width / 2;
            return new Rect(right ? work.Left + half : work.Left, work.Top, half, work.Height);
        }
    }
}
