using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DeskNotes
{
    internal sealed partial class NoteWindow
    {
        static readonly ControlTemplate RowGripTemplate = MakeRowGripTemplate();
        readonly Border insertionLine = new Border {
            IsHitTestVisible = false, Visibility = Visibility.Hidden, Height = 3,
            Background = Paint("#136EAF"), CornerRadius = new CornerRadius(1.5),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left
        };
        readonly DispatcherTimer dragScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        Thumb dragHandle;
        Border dragRow;
        Point dragStart;
        bool dragActive;

        static ControlTemplate MakeRowGripTemplate()
        {
            var area = new FrameworkElementFactory(typeof(Grid));
            area.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            var dots = new GeometryGroup();
            for (int y = 2; y <= 14; y += 6)
                for (int x = 2; x <= 8; x += 6)
                    dots.Children.Add(new EllipseGeometry(new Point(x, y), 1.5, 1.5));
            dots.Freeze();
            var icon = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            icon.SetValue(System.Windows.Shapes.Path.DataProperty, dots);
            icon.SetValue(System.Windows.Shapes.Shape.FillProperty, Paint("#837D6B"));
            icon.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            area.AppendChild(icon);
            return new ControlTemplate(typeof(Thumb)) { VisualTree = area };
        }

        Thumb BuildRowGrip(Border row)
        {
            var grip = new Thumb {
                Template = RowGripTemplate, Width = 22, Height = 35, Cursor = Cursors.SizeNS,
                HorizontalAlignment = HorizontalAlignment.Left, Focusable = true,
                ToolTip = "按住上下拖动，在同组内排序"
            };
            AutomationProperties.SetName(grip, "拖动排序");
            grip.DragStarted += (s,e) => BeginRowDrag(row, grip, Mouse.GetPosition(scroll));
            grip.DragDelta += (s,e) => {
                if (dragHandle == grip) PreviewRowDrag(Mouse.GetPosition(scroll));
            };
            grip.DragCompleted += (s,e) => {
                if (dragHandle == grip) EndRowDrag(Mouse.GetPosition(scroll), e.Canceled);
            };
            return grip;
        }

        void BeginRowDrag(Border row, Thumb grip, Point point)
        {
            if (board.IsHidden || retiring || !rows.Children.Contains(row)) return;
            dragHandle = grip;
            dragRow = row;
            dragStart = point;
            grip.Focus();
        }

        // Point coordinates are relative to the visible scroll viewer. Hit test
        // real row bounds because long text and reminders have variable heights.
        Border PreviewRowDrag(Point point)
        {
            if (dragHandle == null) return null;
            if (!dragActive)
            {
                if (Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                    return null;
                dragActive = true;
                dragRow.Opacity = .58;
                dragScroll.Start();
            }

            insertionLine.Visibility = Visibility.Hidden;
            dragHandle.Cursor = Cursors.No;
            var local = scroll.TranslatePoint(point, rows);
            if (local.X < 0 || local.X >= rows.ActualWidth || point.Y < 0 ||
                point.Y >= scroll.ViewportHeight || local.Y < 0 || local.Y >= rows.ActualHeight)
                return null;

            var source = (Todo)dragRow.Tag;
            foreach (Border row in rows.Children)
            {
                double top = VisualTreeHelper.GetOffset(row).Y;
                double bottom = top + row.ActualHeight;
                if (local.Y < top || local.Y >= bottom) continue;
                if (((Todo)row.Tag).Pinned != source.Pinned) return null;
                dragHandle.Cursor = Cursors.SizeNS;
                if (row == dragRow) return null;
                bool after = local.Y >= (top + bottom) / 2;
                double y = (after ? bottom : top) - local.Y + point.Y;
                insertionLine.Width = Math.Max(0, rows.ActualWidth - 10);
                insertionLine.RenderTransform = new TranslateTransform(5,
                    Math.Max(0, Math.Min(scroll.ViewportHeight - 3, y - 1.5)));
                insertionLine.Visibility = Visibility.Visible;
                return row;
            }
            return null;
        }

        void ScrollDuringDrag(object sender, EventArgs e)
        {
            if (dragHandle == null || !dragHandle.IsMouseCaptured)
            {
                CancelRowDrag();
                return;
            }
            if (scroll.ScrollableHeight <= 0) return;
            var point = Mouse.GetPosition(scroll);
            PreviewRowDrag(point);
            if (dragHandle.Cursor == Cursors.No) return;
            double edge = Math.Min(22, scroll.ViewportHeight / 4);
            int step = point.Y < edge ? -12 : point.Y >= scroll.ViewportHeight - edge ? 12 : 0;
            if (step != 0) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + step);
        }

        void CancelRowDrag()
        {
            if (dragHandle == null) return;
            var handle = dragHandle;
            dragScroll.Stop();
            insertionLine.Visibility = Visibility.Hidden;
            dragRow.Opacity = 1;
            handle.Cursor = Cursors.SizeNS;
            dragActive = false;
            dragHandle = null;
            dragRow = null;
            if (handle.IsDragging) handle.CancelDrag();
        }

        void EndRowDrag(Point point, bool canceled)
        {
            if (dragHandle == null) return;
            var row = dragRow;
            var target = canceled || board.IsHidden || retiring ? null : PreviewRowDrag(point);
            CancelRowDrag();
            if (target == null) return;
            bool after = scroll.TranslatePoint(point, target).Y >= target.ActualHeight / 2;
            if (!Note.MoveWithinGroup((Todo)row.Tag, (Todo)target.Tag, after)) return;

            // Reuse each editor and its undo stack. Remove only the moved row.
            rows.Children.Remove(row);
            int index = rows.Children.IndexOf(target) + (after ? 1 : 0);
            rows.Children.Insert(index, row);
            for (int i = 0; i < rows.Children.Count; i++)
                ((Border)rows.Children[i]).BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0);
            board.Change();
        }
    }
}
