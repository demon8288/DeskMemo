using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using RectPx = System.Drawing.Rectangle;

namespace DeskNotes
{
    internal sealed partial class NoteWindow : Window
    {
        internal readonly Note Note;
        readonly Board board;
        DesktopHost host;
        IntPtr hwnd;
        bool retiring, prepared, arranging, changingDraft;
        Todo draft;
        DoneItem lastDone;
        ContextMenu popup;
        readonly DispatcherTimer undoTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        readonly StackPanel rows = new StackPanel();
        readonly ScrollViewer scroll = new ScrollViewer();
        readonly Grid backdrop = new Grid { IsHitTestVisible = false };
        readonly Border paper = new Border(), tint = new Border(), header = new Border(), footer = new Border();
        readonly TextBlock caption = new TextBlock(), placeholder = new TextBlock();
        readonly TextBox editor = Field(), add = Field();
        readonly Button undo = Flat("撤销",14), retry = Flat("未保存 · 点此重试",13);
        readonly Button hideAll = Flat(new Border { Width = 15, Height = 2, Background = Ink,
            CornerRadius = new CornerRadius(1) },14);
        readonly Button more = Flat("⋯",23), plus = Flat("＋",19);
        readonly Grid headerGrid = new Grid();
        readonly StackPanel footerPanel = new StackPanel();
        readonly Grid compose = new Grid();
        static readonly string[,] ColorsByIndex = {
            {"奶油黄","#FFF9DD","#FFECA1","#73530D"},
            {"晴空蓝","#E4F3FF","#BBE2FF","#195887"},
            {"薄荷绿","#E4FBEA","#BAF3CE","#25633C"},
            {"樱花粉","#FFF0F3","#FFD2DB","#8F3956"},
            {"薰衣紫","#F4EEFF","#E0D1FF","#624395"},
            {"杏子橙","#FFF0DF","#FFD6AB","#8D4819"}
        };
        static readonly Brush Ink = Paint("#202327"), PinnedInk = Paint("#C11F28"), Hairline = Paint("#22122432");
        static readonly object BodySizeKey = new object();
        static SolidColorBrush Paint(string html)
        {
            var result = new SolidColorBrush((Color)ColorConverter.ConvertFromString(html));
            result.Freeze();
            return result;
        }
        static Button Flat(object content, double size)
        {
            var b = new Button { Content = content, FontSize = size, Cursor = Cursors.Hand,
                Background = Brushes.Transparent, Foreground = Ink, BorderThickness = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
            border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            border.AppendChild(presenter);
            b.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            b.MouseEnter += (s,e) => b.Background = Paint("#12000000");
            b.MouseLeave += (s,e) => b.Background = Brushes.Transparent;
            return b;
        }
        static TextBox Field()
        {
            return new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                MinHeight = 27, Padding = new Thickness(0,2,0,2), VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Foreground = Ink,
                TextWrapping = TextWrapping.Wrap, SelectionBrush = Paint("#64AADF"), AcceptsReturn = false };
        }
        Brush Accent { get { return Paint(ColorsByIndex[Note.Color,3]); } }

        internal NoteWindow(Board owner, Note data)
        {
            board = owner;
            Note = data;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowActivated = false;
            // DesktopHost hides the HWND from the taskbar with WS_EX_TOOLWINDOW.
            // Setting WPF ShowInTaskbar=false would also create a hidden owner
            // that Explorer can move separately during Show Desktop.
            ResizeMode = ResizeMode.NoResize;
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Width = Math.Max(258,Math.Min(1800,Note.Width)) + 28;
            MinWidth = 286;
            MinHeight = 127;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = SystemParameters.WorkArea.Left + 60;
            Top = SystemParameters.WorkArea.Top + 60;
            if (data.Height <= 0) SizeToContent = SizeToContent.Height;
            else Height = Math.Max(127,Math.Min(1600,data.Height+28));
            var outer = new Grid { Margin = new Thickness(14) };
            Content = outer;
            var shadow = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(13),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270,
                    Opacity = .22, Color = Color.FromRgb(7,29,51) } };
            // Fade the paper and its shadow together. Text, focus indicators and
            // controls stay opaque even when the wallpaper shows through.
            outer.Children.Add(backdrop);
            backdrop.Children.Add(shadow);
            paper.CornerRadius = new CornerRadius(13);
            paper.BorderBrush = Paint("#35102736");
            paper.BorderThickness = new Thickness(1);
            backdrop.Children.Add(paper);
            backdrop.Opacity = 1 - Note.Transparency / 100.0;
            var body = new DockPanel { Margin = new Thickness(1), Background = Brushes.Transparent };
            outer.Children.Add(body);
            BuildHeader();
            tint.Height = header.Height;
            tint.CornerRadius = header.CornerRadius;
            tint.VerticalAlignment = VerticalAlignment.Top;
            paper.Child = tint;
            DockPanel.SetDock(header,Dock.Top);
            body.Children.Add(header);
            BuildFooter();
            DockPanel.SetDock(footer,Dock.Bottom);
            body.Children.Add(footer);
            scroll.Content = rows;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.PanningMode = PanningMode.VerticalOnly;
            var viewport = new Grid { ClipToBounds = true };
            viewport.Children.Add(scroll);
            viewport.Children.Add(insertionLine);
            body.Children.Add(viewport);
            dragScroll.Tick += ScrollDuringDrag;
            Deactivated += (s,e) => CancelRowDrag();
            BuildGrip(outer);
            ApplyColor();
            RefreshTextSize();
            Rebuild();
            SourceInitialized += (s,e) => {
                hwnd = new WindowInteropHelper(this).Handle;
                host = new DesktopHost(this);
            };
            SizeChanged += (s,e) => {
                if (prepared && !arranging && IsVisible) ScheduleClamp();
            };
            DpiChanged += (s,e) => ScheduleClamp();
            Closing += (s,e) => {
                if (!retiring && !Dispatcher.HasShutdownStarted) { e.Cancel = true; host?.Place(); }
            };
            Closed += (s,e) => { undoTimeout.Stop(); host?.Dispose(); };
            PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Escape && dragHandle != null) { CancelRowDrag(); e.Handled = true; }
                else if (e.Key == Key.F2) { Rename(); e.Handled = true; }
                else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
                { NewNote(); e.Handled = true; }
            };
        }

        void BuildHeader()
        {
            header.Height = 50;
            header.CornerRadius = new CornerRadius(12,12,0,0);
            header.Child = headerGrid;
            headerGrid.Background = Brushes.Transparent;
            caption.Text = Title = Note.Title;
            caption.FontWeight = FontWeights.Bold;
            caption.FontSize = 21;
            caption.Foreground = Ink;
            caption.Margin = new Thickness(17,0,88,0);
            caption.VerticalAlignment = VerticalAlignment.Center;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.ToolTip = "双击修改标题，拖动可移动便签";
            headerGrid.Children.Add(caption);
            editor.MaxLength = 64;
            editor.FontSize = 19;
            editor.FontWeight = FontWeights.SemiBold;
            editor.TextWrapping = TextWrapping.NoWrap;
            editor.Background = Paint("#B0FFFFFF");
            editor.Margin = new Thickness(13,0,89,0);
            editor.Visibility = Visibility.Collapsed;
            editor.LostKeyboardFocus += (s,e) => FinishTitle(true);
            editor.KeyDown += (s,e) => {
                if (e.Key == Key.Enter || e.Key == Key.Escape) {
                    bool accept = e.Key == Key.Enter;
                    e.Handled = true;
                    FinishTitle(accept);
                    Focus();
                }
            };
            headerGrid.Children.Add(editor);
            hideAll.HorizontalAlignment = HorizontalAlignment.Right;
            hideAll.Width = 38;
            hideAll.Height = 34;
            hideAll.Margin = new Thickness(0,0,46,0);
            hideAll.ToolTip = "演示模式 · 隐藏全部便签";
            AutomationProperties.SetName(hideAll,(string)hideAll.ToolTip);
            hideAll.Click += (s,e) => { if (!board.IsHidden) board.TogglePrivacy(); };
            headerGrid.Children.Add(hideAll);
            more.HorizontalAlignment = HorizontalAlignment.Right;
            more.Width = 38;
            more.Height = 34;
            more.Margin = new Thickness(0,0,8,0);
            more.ToolTip = "新建、颜色、透明度、所有便签的字号、已完成记录及更多操作";
            AutomationProperties.SetName(more,"便签菜单");
            more.Click += (s,e) => ShowMenu(false);
            headerGrid.Children.Add(more);
            headerGrid.MouseLeftButtonDown += (s,e) => {
                if (hideAll.IsMouseOver || more.IsMouseOver || editor.IsMouseOver) return;
                if (e.ClickCount >= 2) { Rename(); e.Handled = true; return; }
                Focus();
                if (e.LeftButton == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch (InvalidOperationException) { }
                    EnsureVisible();
                }
            };
            headerGrid.MouseRightButtonUp += (s,e) => {
                if (!editor.IsMouseOver) { ShowMenu(true); e.Handled = true; }
            };
        }

        void Rename()
        {
            editor.Text = Note.Title;
            caption.Visibility = Visibility.Hidden;
            editor.Visibility = Visibility.Visible;
            editor.Focus();
            editor.SelectAll();
        }
        void FinishTitle(bool apply)
        {
            if (editor.Visibility != Visibility.Visible) return;
            var value = editor.Text.Trim();
            if (apply && value != "" && value != Note.Title)
            {
                Note.Title = Title = caption.Text = value;
                board.Change();
            }
            caption.Visibility = Visibility.Visible;
            editor.Visibility = Visibility.Collapsed;
        }

        void BuildFooter()
        {
            footer.BorderBrush = Hairline;
            footer.BorderThickness = new Thickness(0,1,0,0);
            footer.Child = footerPanel;
            retry.Foreground = Paint("#A12525");
            retry.Visibility = Visibility.Collapsed;
            retry.Height = 29;
            retry.Click += (s,e) => { board.Flush(); };
            footerPanel.Children.Add(retry);
            compose.MinHeight = 47;
            footerPanel.Children.Add(compose);
            plus.Width = 28;
            plus.Height = 31;
            plus.HorizontalAlignment = HorizontalAlignment.Left;
            plus.Margin = new Thickness(10,0,0,0);
            plus.Click += (s,e) => {
                if (draft != null) FinishDraft();
                add.Focus();
            };
            AutomationProperties.SetName(plus,"添加事项");
            compose.Children.Add(plus);
            placeholder.Text = "添加事项";
            placeholder.FontSize = 16;
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(40,0,0,0);
            placeholder.VerticalAlignment = VerticalAlignment.Center;
            compose.Children.Add(placeholder);
            add.Margin = new Thickness(38,5,20,5);
            add.MaxHeight = 115;
            add.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            add.FontSize = 16;
            AutomationProperties.SetName(add,"添加事项");
            add.GotKeyboardFocus += (s,e) => { placeholder.Visibility = Visibility.Hidden; };
            add.LostKeyboardFocus += (s,e) => { FinishDraft(); };
            add.TextChanged += (s,e) => DraftChanged();
            add.KeyDown += (s,e) => {
                if (e.Key == Key.Enter) {
                    e.Handled = true;
                    FinishDraft();
                    add.Focus();
                }
                if (e.Key == Key.Escape) {
                    e.Handled = true;
                    FinishDraft();
                    Focus();
                }
            };
            compose.Children.Add(add);
            undo.Height = 31;
            undo.Width = 65;
            undo.HorizontalAlignment = HorizontalAlignment.Right;
            undo.Margin = new Thickness(0,0,16,0);
            undo.Visibility = Visibility.Collapsed;
            undo.FontWeight = FontWeights.SemiBold;
            undo.Click += (s,e) => { if (lastDone != null) board.Restore(lastDone); };
            undoTimeout.Tick += (s,e) => ClearUndo(lastDone);
            compose.Children.Add(undo);
        }

        // While the bottom field is being edited, its content already belongs to
        // the data model. Losing focus or pressing Enter only changes its view.
        void DraftChanged()
        {
            if (changingDraft) return;
            placeholder.Visibility = (add.IsKeyboardFocused || add.Text.Length > 0) ? Visibility.Hidden : Visibility.Visible;
            bool blank = string.IsNullOrWhiteSpace(add.Text);
            if (blank && draft == null) return;
            if (blank) { Note.Items.Remove(draft); draft = null; }
            else
            {
                if (draft == null) { draft = new Todo(); Note.Items.Add(draft); }
                draft.Text = add.Text;
            }
            board.Change();
        }
        internal void FinishDraft()
        {
            if (changingDraft) return;
            changingDraft = true;
            if (draft != null)
            {
                draft.Text = draft.Text.Trim();
                rows.Children.Add(BuildRow(draft));
                AdjustMinimum();
                draft = null;
                scroll.ScrollToEnd();
                board.Change();
            }
            add.Clear();
            add.IsUndoEnabled = false;
            add.IsUndoEnabled = true;
            placeholder.Visibility = add.IsKeyboardFocused ? Visibility.Hidden : Visibility.Visible;
            changingDraft = false;
        }

        Border BuildRow(Todo task)
        {
            var row = new Border { BorderBrush = Hairline, MinHeight = 47, Tag = task,
                BorderThickness = new Thickness(0, rows.Children.Count == 0 ? 0 : 1,0,0) };
            var line = new Grid();
            row.Child = line;
            line.Children.Add(BuildRowGrip(row));
            var pin = Flat(task.Pinned ? "★" : "☆",20);
            pin.FontFamily = new FontFamily("Segoe UI Symbol");
            pin.Foreground = task.Pinned ? Paint("#BF7000") : Paint("#77756B");
            pin.ToolTip = task.Pinned ? "取消置顶" : "重要事项置顶";
            AutomationProperties.SetName(pin,(string)pin.ToolTip);
            pin.Width = 32;
            pin.Height = 35;
            pin.Margin = new Thickness(22,0,0,0);
            pin.HorizontalAlignment = HorizontalAlignment.Left;
            pin.Click += (s,e) => TogglePin(task);
            line.Children.Add(pin);

            var field = Field();
            field.Margin = new Thickness(54,5,70,5);
            field.Text = task.Text;
            field.SetResourceReference(Control.FontSizeProperty, BodySizeKey);
            if (task.Pinned)
            {
                field.FontWeight = FontWeights.Bold;
                field.Foreground = PinnedInk;
            }
            field.TextChanged += (s,e) => {
                if (!string.IsNullOrWhiteSpace(field.Text)) { task.Text = field.Text; board.Change(); }
            };
            field.LostKeyboardFocus += (s,e) => {
                if (string.IsNullOrWhiteSpace(field.Text)) field.Text = task.Text;
            };
            field.KeyDown += (s,e) => {
                if (e.Key == Key.Enter) { add.Focus(); e.Handled = true; }
                if (e.Key == Key.Escape) { Focus(); e.Handled = true; }
            };
            var editMenu = new ContextMenu { FontSize=14, FontFamily=FontFamily };
            AddMenu(editMenu,(string)pin.ToolTip,() => TogglePin(task));
            string reminderLabel = task.DueUtc.HasValue ? "修改到期提醒" : "设置到期提醒";
            AddMenu(editMenu,reminderLabel,() => board.EditReminder(Note,task));
            if (task.DueUtc.HasValue)
                AddMenu(editMenu,"取消提醒",() => board.CancelReminder(Note,task));
            editMenu.Items.Add(new Separator());
            AddMenu(editMenu,"剪切",() => field.Cut());
            AddMenu(editMenu,"复制",() => field.Copy());
            AddMenu(editMenu,"粘贴",() => field.Paste());
            AddMenu(editMenu,"全选",() => field.SelectAll());
            editMenu.Items.Add(new Separator());
            AddMenu(editMenu,"删除此条待办",() => {
                if (Confirm("删除这条待办？它不会进入已完成记录。")) board.RemoveItem(Note,task);
            });
            field.ContextMenu = editMenu;
            editMenu.Opened += (s,e) => popup = editMenu;
            line.Children.Add(field);
            var clock = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M 17,9 A 8,8 0 1 1 1,9 A 8,8 0 1 1 17,9 M 9,4.5 L 9,9 12.5,11"),
                Stroke = task.DueUtc.HasValue ? Accent : Paint("#6C7179"), StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            var reminder = Flat(clock,14);
            reminder.HorizontalAlignment = HorizontalAlignment.Right;
            reminder.Height = 35;
            reminder.Width = 30;
            reminder.Margin = new Thickness(0,0,40,0);
            reminder.ToolTip = reminderLabel;
            AutomationProperties.SetName(reminder,reminderLabel);
            reminder.Click += (s,e) => board.EditReminder(Note,task);
            line.Children.Add(reminder);
            if (task.DueUtc.HasValue)
            {
                // Let the date use the space under the clock and checkbox on narrow notes.
                line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var when = task.DueUtc.Value.ToLocalTime();
                var due = Flat(when.ToString("yyyy-MM-dd HH:mm"),13);
                due.Height = 23;
                due.Margin = new Thickness(54,0,5,4);
                due.HorizontalAlignment = HorizontalAlignment.Left;
                due.Foreground = Accent;
                due.ToolTip = "点击修改或取消到期提醒";
                due.Click += (s,e) => board.EditReminder(Note, task);
                Grid.SetRow(due,1);
                line.Children.Add(due);
            }
            var mark = new TextBlock { Text = "✓", FontFamily = new FontFamily("Segoe UI Symbol"),
                FontSize = 14, Foreground = Accent, FontWeight = FontWeights.Bold, Visibility = Visibility.Hidden,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var box = new Border { Width = 21, Height = 21, BorderThickness = new Thickness(1.6),
                BorderBrush = Paint("#D523292D"), CornerRadius = new CornerRadius(5), Child = mark };
            var check = Flat(box,14);
            check.Width = 36;
            check.Height = 35;
            check.HorizontalAlignment = HorizontalAlignment.Right;
            check.Margin = new Thickness(0,0,4,0);
            check.ToolTip = "标记为已完成";
            AutomationProperties.SetName(check,"标记为已完成");
            check.MouseEnter += (s,e) => mark.Visibility = Visibility.Visible;
            check.MouseLeave += (s,e) => mark.Visibility = Visibility.Hidden;
            check.Click += (s,e) => board.Complete(Note,task);
            line.Children.Add(check);
            return row;
        }

        void TogglePin(Todo task)
        {
            if (board.IsHidden || !Note.Items.Contains(task)) return;
            Note.TogglePin(task);
            board.Change();
            Rebuild();
            var target = rows.Children.OfType<Border>().First(r => r.Tag == task);
            target.BringIntoView();
        }

        internal void Rebuild()
        {
            CancelRowDrag();
            rows.Children.Clear();
            foreach (var item in Note.OrderedItems())
                if (item != draft) rows.Children.Add(BuildRow(item));
            AdjustMinimum();
        }
        internal void RefreshReminder(Todo task)
        {
            CancelRowDrag();
            var row = rows.Children.OfType<Border>().FirstOrDefault(r => r.Tag == task);
            if (row == null) return;
            var replacement = BuildRow(task);
            replacement.BorderThickness = row.BorderThickness;
            int index = rows.Children.IndexOf(row);
            rows.Children.RemoveAt(index);
            rows.Children.Insert(index,replacement);
        }
        void AdjustMinimum()
        {
            // In automatic mode WPF must measure the actual rows before resizing.
            // Raising MinHeight during the first layout can lock in one line and
            // leave the scroll viewer reporting its previous, empty extent.
            MinHeight = SizeToContent == SizeToContent.Height ? 127 :
                127 + (rows.Children.Count > 0 ? 47 : 0) + (retry.Visibility == Visibility.Visible ? 29 : 0);
        }
        internal void Completed(DoneItem done)
        {
            Rebuild();
            lastDone = done;
            undo.Content = "↶ 撤销";
            undo.Visibility = Visibility.Visible;
            add.Margin = new Thickness(38,5,85,5);
            undoTimeout.Stop();
            undoTimeout.Start();
        }
        internal void ClearUndo(DoneItem done)
        {
            if (done != lastDone) return;
            undoTimeout.Stop();
            lastDone = null;
            undo.Visibility = Visibility.Collapsed;
            add.Margin = new Thickness(38,5,20,5);
        }
        internal void ClearUndoIfChanged(HashSet<DoneItem> changed)
        {
            if (lastDone != null && changed.Contains(lastDone)) ClearUndo(lastDone);
        }
        internal void SetError(string error)
        {
            retry.ToolTip = error;
            retry.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            AdjustMinimum();
        }

        static double BodyFontSize(NoteTextSize size)
        {
            switch (size)
            {
                case NoteTextSize.Small: return 15;
                case NoteTextSize.Large: return 20;
                default: return 17;
            }
        }
        internal void RefreshTextSize()
        {
            // Refresh only task editors, preserving their selection and undo history.
            rows.Resources[BodySizeKey] = BodyFontSize(board.Data.TextSize);
        }

        void ApplyColor()
        {
            paper.Background = Paint(ColorsByIndex[Note.Color,1]);
            tint.Background = Paint(ColorsByIndex[Note.Color,2]);
            placeholder.Foreground = plus.Foreground = undo.Foreground = Accent;
        }
        static MenuItem AddMenu(ItemsControl parent, string title, Action action)
        {
            var item = new MenuItem { Header = title, Padding = new Thickness(6,5,12,5) };
            item.Click += (s,e) => action();
            parent.Items.Add(item);
            return item;
        }
        void AddTransparencyMenu(ContextMenu menu)
        {
            var option = AddMenu(menu,"便签透明度",() => {});
            var panel = new StackPanel { Width = 186, Margin = new Thickness(6,5,6,5) };
            var value = new TextBlock { Foreground = Ink, Margin = new Thickness(0,0,0,7) };
            var slider = new Slider {
                Minimum = 0, Maximum = Note.MaxTransparency, Value = Note.Transparency,
                TickFrequency = 5, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
                SmallChange = 5, LargeChange = 10
            };
            AutomationProperties.SetName(slider,"便签透明度");
            Action update = () => {
                option.InputGestureText = Note.Transparency + "%";
                value.Text = "背景透明度  " + Note.Transparency + "%";
                backdrop.Opacity = 1 - Note.Transparency / 100.0;
            };
            update();
            Action apply = () => {
                board.Data.SetTransparency(Note,(int)Math.Round(slider.Value));
                update();
                board.Change();
            };
            slider.ValueChanged += (s,e) => apply();
            panel.Children.Add(value);
            panel.Children.Add(slider);
            option.Items.Add(new MenuItem { Header = panel, StaysOpenOnClick = true });
            AddMenu(option,"恢复不透明",() => {
                if (slider.Value == 0) apply();
                else slider.Value = 0;
            });
        }
        void AddTextSizeMenu(ContextMenu menu)
        {
            var sizes = AddMenu(menu, "字号（所有便签）", () => {});
            void AddChoice(string label, NoteTextSize size)
            {
                var choice = AddMenu(sizes, label, () => board.SetTextSize(size));
                choice.FontSize = BodyFontSize(size);
                choice.IsCheckable = true;
                choice.IsChecked = board.Data.TextSize == size;
                if (choice.IsChecked) sizes.InputGestureText = label;
                if (size == NoteTextSize.Standard) choice.InputGestureText = "默认";
            }
            AddChoice("小", NoteTextSize.Small);
            AddChoice("标准", NoteTextSize.Standard);
            AddChoice("大", NoteTextSize.Large);
        }

        void NewNote()
        {
            board.Add(Note);
        }
        void ShowMenu(bool mouse)
        {
            FinishTitle(true);
            var list = new ContextMenu { FontFamily = FontFamily, FontSize = 14, PlacementTarget = more,
                Placement = mouse ? PlacementMode.MousePoint : PlacementMode.Bottom };
            AddMenu(list,"新建便签",NewNote).InputGestureText = "Ctrl+N";
            AddMenu(list,"修改标题",() => Dispatcher.BeginInvoke(new Action(Rename))).InputGestureText = "F2";
            var palette = AddMenu(list,"便签颜色",() => {});
            for (int i=0; i<6; i++)
            {
                int index = i;
                var option = AddMenu(palette,ColorsByIndex[i,0],() => {
                    Note.Color = index;
                    ApplyColor();
                    Rebuild();
                    board.Change();
                });
                option.Icon = new Border { Width=15,Height=15,CornerRadius=new CornerRadius(7.5),
                    BorderBrush=Hairline, BorderThickness=new Thickness(1), Background=Paint(ColorsByIndex[i,2]) };
                if (i == Note.Color) option.FontWeight = FontWeights.Bold;
            }
            AddTransparencyMenu(list);
            AddTextSizeMenu(list);
            AddMenu(list,"按内容调整高度",() => {
                Note.Height = 0;
                SizeToContent = SizeToContent.Height;
                AdjustMinimum();
                board.Change();
            });
            list.Items.Add(new Separator());
            AddMenu(list,"已完成记录",board.ShowHistory);
            AddMenu(list,"演示模式 · 隐藏全部",board.TogglePrivacy);
            list.Items.Add(new Separator());
            AddMenu(list,"删除此便签",() => {
                if (Confirm("删除这张便签和其中的 " + Note.Items.Count + " 条待办？\n已完成的历史记录仍会保留。"))
                    board.RemoveNote(Note);
            }).Foreground = Paint("#A92535");
            MenuBrand.AddNote(list,board.CheckForUpdates);
            popup = list;
            list.IsOpen = true;
        }
        bool Confirm(string message)
        {
            return MessageBox.Show(this,message,AppInfo.Name,MessageBoxButton.YesNo,
                MessageBoxImage.Question,MessageBoxResult.No) == MessageBoxResult.Yes && !board.IsHidden;
        }

        void BuildGrip(Grid outer)
        {
            var grip = new Thumb { Width = 17, Height = 17, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0,0,3,3), Cursor = Cursors.SizeNWSE,
                ToolTip = "拖动调整便签大小", Focusable = false };
            var area = new FrameworkElementFactory(typeof(Grid));
            area.SetValue(Panel.BackgroundProperty,Brushes.Transparent);
            var lines = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            lines.SetValue(System.Windows.Shapes.Path.DataProperty,Geometry.Parse("M 4,13 L 13,4 M 9,13 L 13,9"));
            lines.SetValue(System.Windows.Shapes.Shape.StrokeProperty,Paint("#48455465"));
            area.AppendChild(lines);
            grip.Template = new ControlTemplate(typeof(Thumb)) { VisualTree = area };
            grip.DragStarted += (s,e) => {
                double h = ActualHeight;
                SizeToContent = SizeToContent.Manual;
                AdjustMinimum();
                Height = h;
            };
            grip.DragDelta += (s,e) => {
                Width = Math.Max(MinWidth,Math.Min(MaxWidth,ActualWidth+e.HorizontalChange));
                Height = Math.Max(MinHeight,Math.Min(MaxHeight,ActualHeight+e.VerticalChange));
                Note.Width = Width - 28;
                Note.Height = Height - 28;
                board.Change();
            };
            grip.DragCompleted += (s,e) => EnsureVisible();
            outer.Children.Add(grip);
        }
        internal void Present()
        {
            if (retiring || board.IsHidden) return;
            if (!IsVisible) Show();
            UpdateLayout();
            if (!prepared)
            {
                var rect = Bounds();
                int x=(int)Note.X, y=(int)Note.Y;
                if (Note.X == -99999)
                {
                    var area = Forms.Screen.PrimaryScreen.WorkingArea;
                    int gap = Math.Max(15,area.Width / 80);
                    int columns = Math.Max(1,(area.Width-gap) / Math.Max(1,rect.Width));
                    int index = Math.Max(0,board.Data.Notes.IndexOf(Note));
                    x = area.Right - gap - rect.Width * (1 + index % columns);
                    y = area.Top + Math.Max(45,area.Height / 11) + 58 * ((index/columns) % 10);
                    for (int i=0; i<16 && board.Windows.Values.Any(w => w != this &&
                        Math.Abs(w.Note.X-x)<45 && Math.Abs(w.Note.Y-y)<36); i++) y += 52;
                }
                Move(x,y);
                prepared = true;
            }
            EnsureVisible();
            host?.Place();
        }
        bool pending;
        void ScheduleClamp()
        {
            if (pending || retiring) return;
            pending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(() => {
                pending = false;
                EnsureVisible();
            }));
        }
        // Store the screen origin in physical pixels and the size in scalable WPF units.
        internal void EnsureVisible()
        {
            if (retiring || !prepared || !IsVisible || arranging) return;
            arranging = true;
            try
            {
                var rect = Bounds();
                var area = Forms.Screen.FromRectangle(rect).WorkingArea;
                var scale = VisualTreeHelper.GetDpi(this);
                MaxWidth = Math.Max(MinWidth,area.Width/scale.DpiScaleX);
                MaxHeight = Math.Max(MinHeight,area.Height/scale.DpiScaleY);
                UpdateLayout();
                rect = Bounds();
                int x = Math.Max(area.Left,Math.Min(rect.Left,area.Right-rect.Width));
                int y = Math.Max(area.Top,Math.Min(rect.Top,area.Bottom-rect.Height));
                if (rect.Left != x || rect.Top != y) Move(x,y);
                if (Note.X != x || Note.Y != y)
                {
                    Note.X = x; Note.Y = y;
                    board.Change();
                }
            }
            finally { arranging = false; }
        }

        internal void CommitEditors()
        {
            FinishTitle(true);
            FinishDraft();
        }
        internal void Conceal()
        {
            CancelRowDrag();
            if (popup != null) popup.IsOpen = false;
            CommitEditors();
            ClearUndo(lastDone);
            Hide();
        }
        internal void Retire()
        {
            CancelRowDrag();
            retiring = true;
            if (popup != null) popup.IsOpen = false;
            Close();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect { public int Left,Top,Right,Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out NativeRect r);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
        internal RectPx Bounds()
        {
            NativeRect r;
            GetWindowRect(hwnd,out r);
            return RectPx.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
        }
        void Move(int x,int y) { SetWindowPos(hwnd,IntPtr.Zero,x,y,0,0,0x15); }
    }
}
