using System;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace DeskNotes
{
    internal static class MenuBrand
    {
        const string Check = "检查更新";
        const string Hint = "发现新版本将自动更新并重新打开" + AppInfo.Name;
        static string Caption { get { return AppInfo.Name + "  " + AppInfo.DisplayVersion; } }
        static readonly BitmapSource Logo = LoadLogo();

        static BitmapSource LoadLogo()
        {
            using (var icon = Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location))
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(32,32));
                image.Freeze();
                return image;
            }
        }

        internal static void AddNote(ContextMenu menu, Action check)
        {
            var text = new TextBlock {
                Text = Caption, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(71,85,105)),
                Margin = new Thickness(41,0,14,0), HorizontalAlignment = HorizontalAlignment.Left
            };
            var button = new Button {
                Content = Check, ToolTip = Hint, FontSize = 13, Padding = new Thickness(8,3,8,3),
                Foreground = new SolidColorBrush(Color.FromRgb(24,93,147)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(167,198,226)),
                Background = Brushes.White, Cursor = Cursors.Hand,
                Margin = new Thickness(0,6,8,6)
            };
            AutomationProperties.SetName(button,Check);
            var panel = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(246,248,250)) };
            DockPanel.SetDock(button,Dock.Right);
            panel.Children.Add(button);
            var body = new Grid();
            body.Children.Add(new Image { Source = Logo, Width = 17, Height = 17,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4,0,0,0) });
            body.Children.Add(text);
            panel.Children.Add(body);

            // A normal menu header reserves extra width for shortcut keys and submenu arrows.
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentProperty,new TemplateBindingExtension(FrameworkElement.TagProperty));
            var item = new MenuItem {
                Header = Caption, Tag = panel, Template = new ControlTemplate(typeof(MenuItem)) { VisualTree = presenter }
            };
            item.Loaded += (s,e) => {
                // Follow the active Windows menu theme's header column.
                var first = menu.Items[0] as MenuItem;
                var title = first?.Template?.FindName("menuHeaderContainer",first) as FrameworkElement;
                if (title != null) text.Margin = new Thickness(title.TranslatePoint(new Point(),first).X,0,14,0);
            };
            item.IsKeyboardFocusWithinChanged += (s,e) =>
                button.Background = item.IsKeyboardFocusWithin ? Brushes.LightBlue : Brushes.White;
            AutomationProperties.SetName(item,Caption + "，" + Check);
            // The title is read-only. Only the button, or Enter on the focused item, runs the check.
            item.PreviewMouseLeftButtonDown += (s,e) => { if (!button.IsMouseOver) e.Handled = true; };
            item.PreviewMouseLeftButtonUp += (s,e) => { if (!button.IsMouseOver) e.Handled = true; };
            RoutedEventHandler invoke = (s,e) => {
                e.Handled = true;
                menu.IsOpen = false;
                check();
            };
            button.Click += invoke;
            item.Click += invoke;
            menu.Items.Add(new Separator());
            menu.Items.Add(item);
        }

        internal static void AddTray(Forms.ContextMenuStrip menu, Drawing.Icon icon, Action check)
        {
            var panel = new Forms.UserControl {
                AutoScaleMode = Forms.AutoScaleMode.None, Font = menu.Font,
                BackColor = Drawing.Color.FromArgb(246,248,250)
            };
            var logo = icon.ToBitmap();
            panel.Disposed += (s,e) => logo.Dispose();
            var label = new Forms.Label {
                Text = Caption, ForeColor = Drawing.Color.FromArgb(71,85,105),
                TextAlign = Drawing.ContentAlignment.MiddleLeft
            };
            var button = new Forms.Button {
                Text = Check, AccessibleName = Check, AccessibleDescription = Hint,
                FlatStyle = Forms.FlatStyle.Flat, BackColor = Drawing.Color.White,
                ForeColor = Drawing.Color.FromArgb(24,93,147), Cursor = Forms.Cursors.Hand
            };
            button.FlatAppearance.BorderColor = Drawing.Color.FromArgb(167,198,226);
            button.FlatAppearance.MouseOverBackColor = Drawing.Color.FromArgb(232,243,255);
            // Hosted controls have no parent form to supply a default Enter button.
            button.KeyDown += (s,e) => {
                if (e.KeyData != Forms.Keys.Enter) return;
                e.SuppressKeyPress = true;
                button.PerformClick();
            };
            button.Click += (s,e) => {
                menu.Close();
                check();
            };
            panel.Controls.AddRange(new Forms.Control[] { label, button });
            var host = new Forms.ToolStripControlHost(panel) {
                AutoSize = false, Margin = Forms.Padding.Empty, Padding = Forms.Padding.Empty
            };
            Action layout = () => {
                Func<int,int> px = n => (int)Math.Round(n * menu.DeviceDpi / 96.0);
                int versionWidth = label.PreferredWidth;
                int buttonWidth = Forms.TextRenderer.MeasureText(Check,menu.Font).Width + px(14);
                int height = Math.Max(px(42),menu.Font.Height + px(22));
                int buttonLeft = px(1) + versionWidth + px(12);
                host.Size = new Drawing.Size(buttonLeft + buttonWidth,height);
                label.SetBounds(px(1),0,versionWidth,height);
                button.SetBounds(buttonLeft,px(7),buttonWidth,height - 2*px(7));
            };
            // The host starts at the text column. Paint the icon in the native gutter.
            menu.Paint += (s,e) => {
                var r = host.Bounds;
                int side = (int)Math.Round(17 * menu.DeviceDpi / 96.0);
                using (var brush = new Drawing.SolidBrush(panel.BackColor))
                    e.Graphics.FillRectangle(brush,1,r.Top,menu.ClientSize.Width-2,r.Height);
                e.Graphics.DrawImage(logo,(r.Left-side)/2,r.Top+(r.Height-side)/2,side,side);
            };
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(host);
            layout();
            menu.Opening += (s,e) => layout();
            panel.DpiChangedAfterParent += (s,e) => layout();
        }
    }
}
