using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace DeskNotes
{
    internal sealed class HistoryWindow : Window
    {
        private static readonly string[] Colors =
            { "#FFDB61", "#85C8FF", "#89DAA9", "#FFA6B4", "#C5ABFF", "#FFBA80" };
        private readonly NotesData data;
        private readonly Func<DoneItem[],bool> restore, delete;
        private readonly TextBox search;
        private readonly TextBlock count, empty, selectionCount, question, error;
        private readonly ListBox list;
        private readonly CheckBox selectAll;
        private readonly Button restoreSelected, deleteSelected;
        private readonly Border confirmation;
        private readonly HashSet<DoneItem> selected = new HashSet<DoneItem>();
        private List<Row> rows, matches;
        private Row pending;
        private DoneItem[] pendingBatch;

        private sealed class Row : INotifyPropertyChanged
        {
            private readonly HistoryWindow owner;
            internal readonly DoneItem Item;
            public string Text { get { return Item.Text; } }
            public string Source { get { return string.IsNullOrWhiteSpace(Item.NoteTitle) ? "未命名便签" : Item.NoteTitle; } }
            public string Dot { get { return Colors[Item.Color]; } }
            public string Time { get; }
            public bool Selected
            {
                get { return owner.selected.Contains(Item); }
                set { if (Mark(value)) owner.UpdateActions(); }
            }
            public Visibility Confirm { get; private set; }
            public event PropertyChangedEventHandler PropertyChanged;

            internal Row(HistoryWindow owner, DoneItem item)
            {
                this.owner = owner;
                Item = item;
                Time = Item.CompletedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                Confirm = Visibility.Collapsed;
            }
            internal bool Matches(string[] terms)
            {
                foreach (var word in terms)
                    if (Text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                        Source.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                        Time.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
                return true;
            }
            internal bool Mark(bool value)
            {
                if (!(value ? owner.selected.Add(Item) : owner.selected.Remove(Item))) return false;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
                return true;
            }
            internal void Ask(bool value)
            {
                Confirm = value ? Visibility.Visible : Visibility.Collapsed;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Confirm"));
            }
        }

        public HistoryWindow(NotesData data, Func<DoneItem[],bool> restore, Func<DoneItem[],bool> delete)
        {
            this.data = data;
            this.restore = restore;
            this.delete = delete;
            Title = "已完成 · " + AppInfo.Name;
            Width = Math.Min(650, SystemParameters.WorkArea.Width);
            Height = Math.Min(590, SystemParameters.WorkArea.Height);
            MinWidth = 460;
            MinHeight = 320;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
            FontSize = 14;
            Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));
            UseLayoutRounding = true;
            var root = (Grid)XamlReader.Parse(Layout);
            Content = root;
            search = (TextBox)root.FindName("Search");
            count = (TextBlock)root.FindName("Count");
            empty = (TextBlock)root.FindName("Empty");
            list = (ListBox)root.FindName("Records");
            selectAll = (CheckBox)root.FindName("SelectAll");
            selectionCount = (TextBlock)root.FindName("SelectionCount");
            restoreSelected = (Button)root.FindName("RestoreSelected");
            deleteSelected = (Button)root.FindName("DeleteSelected");
            confirmation = (Border)root.FindName("Confirmation");
            question = (TextBlock)root.FindName("Question");
            error = (TextBlock)root.FindName("Error");
            root.AddHandler(Button.ClickEvent, new RoutedEventHandler(ClickAction));
            selectAll.Click += (s,e) => SelectMatches(selected.Count != matches.Count);
            search.TextChanged += (s,e) =>
            {
                // A changed filter must never act on hidden checkmarks.
                if (selected.Count != 0) foreach (var row in matches) row.Mark(false);
                Filter();
                if (matches.Count > 0) list.ScrollIntoView(matches[0]);
            };
            Loaded += (s, e) => search.Focus();
            Refresh();
        }

        public void Refresh()
        {
            rows = data.History.OrderByDescending(d => d.CompletedUtc).Select(d => new Row(this,d)).ToList();
            Filter();
        }

        private void Filter()
        {
            var terms = search.Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            matches = terms.Length == 0 ? rows : rows.Where(r => r.Matches(terms)).ToList();
            if (selected.Count != 0) selected.IntersectWith(matches.Select(r => r.Item));
            list.ItemsSource = matches;
            selectAll.Content = terms.Length == 0 ? "全选" : "全选结果";
            selectAll.IsEnabled = matches.Count != 0;
            count.Text = (terms.Length == 0 ? "共 " : "找到 ") + matches.Count + " 条";
            empty.Text = terms.Length == 0 ? "勾选完成的事项会出现在这里" : "没有匹配的记录，试试其他关键词";
            empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateActions();
        }

        private void SelectMatches(bool value)
        {
            // Update the models, including rows not yet realized by the virtualized ListBox.
            foreach (var row in matches) row.Mark(value);
            UpdateActions();
        }

        private void CancelConfirmation()
        {
            pending?.Ask(false);
            pending = null;
            pendingBatch = null;
            confirmation.Visibility = Visibility.Collapsed;
            error.Visibility = Visibility.Collapsed;
        }

        private void UpdateActions()
        {
            CancelConfirmation();
            int n = selected.Count;
            selectionCount.Text = "已选 " + n + " 条";
            selectAll.IsChecked = n == 0 ? false : n == matches.Count ? true : (bool?)null;
            restoreSelected.IsEnabled = deleteSelected.IsEnabled = n > 0;
        }

        private void Apply(Func<DoneItem[],bool> action, DoneItem[] items)
        {
            if (items.Length > 0 && !action(items)) error.Visibility = Visibility.Visible;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                search.Focus();
                search.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (pending != null || pendingBatch != null) CancelConfirmation();
                else if (selected.Count != 0) SelectMatches(false);
                else if (search.Text.Length > 0) search.Clear();
                else Close();
                e.Handled = true;
            }
            base.OnPreviewKeyDown(e);
        }

        private void ClickAction(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            if (button == null) return;
            var row = button.DataContext as Row;
            var batch = pendingBatch;
            bool confirmed = row != null && row == pending;
            CancelConfirmation();
            switch (button.Tag as string)
            {
                case "clear": search.Clear(); search.Focus(); return;
                case "restoreSelected":
                case "askSelected":
                    if (selected.Count == 0) return;
                    var items = matches.Where(r => r.Selected).Select(r => r.Item).ToArray();
                    if (button == restoreSelected) Apply(restore,items);
                    else
                    {
                        pendingBatch = items;
                        question.Text = "确定删除所选的 " + items.Length + " 条记录？删除后无法恢复。";
                        confirmation.Visibility = Visibility.Visible;
                    }
                    return;
                case "deleteSelected":
                    if (batch != null) Apply(delete,batch);
                    return;
            }
            if (row == null || !data.History.Contains(row.Item)) return;
            switch (button.Tag as string)
            {
                case "restore": Apply(restore,new[] { row.Item }); break;
                case "ask":
                    pending = row;
                    row.Ask(true);
                    // Keep the confirmation visible even for the last row of a scrolled list.
                    var card = ItemsControl.ContainerFromElement(list, button) as ListBoxItem;
                    if (card != null)
                    {
                        card.UpdateLayout();
                        double height = Math.Min(card.ActualHeight, 140);
                        card.BringIntoView(new Rect(0, card.ActualHeight - height, 1, height));
                    }
                    break;
                case "delete": if (confirmed) Apply(delete,new[] { row.Item }); break;
            }
        }

        // Only this static template is parsed. All note content is bound as plain text.
        private const string Layout = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Margin='20,16,16,12'>
  <Grid.Resources>
    <Style TargetType='Button'>
      <Setter Property='Background' Value='#EFF2F6'/>
      <Setter Property='Foreground' Value='#3D4A5E'/>
      <Setter Property='Padding' Value='12,5'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Box' CornerRadius='7' Padding='{TemplateBinding Padding}'
                    BorderThickness='1' BorderBrush='Transparent' Background='{TemplateBinding Background}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#9BA8BC'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#2370C2'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='Box' Property='Opacity' Value='0.68'/></Trigger>
              <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Box' Property='Opacity' Value='0.52'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType='CheckBox'>
      <Setter Property='Foreground' Value='#31435C'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='CheckBox'>
            <StackPanel Orientation='Horizontal' Background='Transparent'>
              <Border x:Name='Tick' CornerRadius='4' Width='18' Height='18' Margin='0,2,9,2'
                      Background='White' BorderBrush='#8091A8' BorderThickness='1.2'>
                <Path x:Name='Mark' HorizontalAlignment='Center' VerticalAlignment='Center'
                      Stroke='White' StrokeThickness='2' StrokeLineJoin='Round' Visibility='Hidden'
                      Data='M0,4 L4,8 L11,0'/>
              </Border>
              <ContentPresenter VerticalAlignment='Center'/>
            </StackPanel>
            <ControlTemplate.Triggers>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='Tick' Property='Background' Value='#216ABE'/>
                <Setter TargetName='Tick' Property='BorderBrush' Value='#216ABE'/>
                <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
              </Trigger>
              <Trigger Property='IsChecked' Value='{x:Null}'>
                <Setter TargetName='Tick' Property='Background' Value='#216ABE'/>
                <Setter TargetName='Tick' Property='BorderBrush' Value='#216ABE'/>
                <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
                <Setter TargetName='Mark' Property='Data' Value='M0,0 L10,0'/>
              </Trigger>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Tick' Property='BorderBrush' Value='#1252A0'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Tick' Property='BorderBrush' Value='#153564'/></Trigger>
              <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.52'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Grid.Resources>
  <Grid.RowDefinitions>
    <RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='Auto'/>
    <RowDefinition Height='Auto'/><RowDefinition Height='*'/>
  </Grid.RowDefinitions>
  <DockPanel Margin='1,0,4,12'>
    <TextBlock x:Name='Count' Foreground='#58677B' DockPanel.Dock='Right' VerticalAlignment='Center'/>
    <TextBlock Text='完成记录' Foreground='#19263A' FontWeight='SemiBold' FontSize='21'/>
  </DockPanel>
  <Border Grid.Row='1' Background='White' BorderBrush='#DCE2E9' BorderThickness='1'
          Margin='0,0,4,10' CornerRadius='9' Padding='12,5,5,5'>
    <DockPanel>
      <Path DockPanel.Dock='Left' VerticalAlignment='Center' Stroke='#687589' StrokeThickness='1.6'
            Margin='0,0,10,0' Data='M13,7 A6,6 0 1 0 1,7 A6,6 0 1 0 13,7 M11.5,11.5 L16,16'/>
      <Button Tag='clear' Content='×' ToolTip='清空搜索' DockPanel.Dock='Right' FontSize='18'
              Padding='8,0' Background='White'/>
      <Grid>
        <TextBox x:Name='Search' BorderThickness='0' Background='Transparent' VerticalContentAlignment='Center'
                 Padding='0,1' Foreground='#19263A' FontSize='15' AutomationProperties.Name='搜索事项、便签名称或完成日期'
                 ToolTip='可用空格分隔多个关键词，例如 Excel 2026-12-30。更改搜索会清空勾选。'/>
        <DockPanel IsHitTestVisible='False' VerticalAlignment='Center' Margin='2,0,4,0'>
          <DockPanel.Style>
            <Style TargetType='DockPanel'>
              <Setter Property='Visibility' Value='Collapsed'/>
              <Style.Triggers>
                <DataTrigger Binding='{Binding Text, ElementName=Search}' Value=''>
                  <Setter Property='Visibility' Value='Visible'/>
                </DataTrigger>
              </Style.Triggers>
            </Style>
          </DockPanel.Style>
          <TextBlock DockPanel.Dock='Right' Text='Ctrl+F' FontSize='13' Foreground='#738196' VerticalAlignment='Center'/>
          <TextBlock Text='搜索事项、便签名称或完成日期' Foreground='#738196' TextTrimming='CharacterEllipsis'/>
        </DockPanel>
      </Grid>
    </DockPanel>
  </Border>
  <DockPanel Grid.Row='2' Margin='14,0,4,10'>
    <Button x:Name='DeleteSelected' Tag='askSelected' Content='批量删除' DockPanel.Dock='Right'
            Background='#FCE9EB' Foreground='#AB2D3C' Margin='8,0,0,0'/>
    <Button x:Name='RestoreSelected' Tag='restoreSelected' Content='批量恢复' DockPanel.Dock='Right'
            Background='#216ABE' Foreground='White' Margin='8,0,0,0'/>
    <CheckBox x:Name='SelectAll' DockPanel.Dock='Left' VerticalAlignment='Center'
              ToolTip='仅全选或取消选择当前搜索结果'/>
    <TextBlock x:Name='SelectionCount' Margin='14,0,0,0' Foreground='#58677B' VerticalAlignment='Center'/>
  </DockPanel>
  <Border x:Name='Confirmation' Grid.Row='3' Background='#FFE9EC' CornerRadius='8' Margin='0,0,4,10'
          Padding='12,8' Visibility='Collapsed'>
    <DockPanel>
      <StackPanel DockPanel.Dock='Right' Orientation='Horizontal' VerticalAlignment='Center' Margin='8,0,0,0'>
        <Button Content='取消' Tag='cancelSelected' Background='White' Margin='0,0,8,0'/>
        <Button Content='确认删除' Tag='deleteSelected' Foreground='White' Background='#B52E3C'/>
      </StackPanel>
      <TextBlock x:Name='Question' TextWrapping='Wrap' Foreground='#962C38' VerticalAlignment='Center'/>
    </DockPanel>
  </Border>
  <TextBlock Grid.Row='3' x:Name='Error' Foreground='#962C38' TextWrapping='Wrap' Margin='0,0,4,10'
             Text='操作未完成，记录已保留。请检查数据目录后重试。' Visibility='Collapsed'/>
  <ListBox x:Name='Records' Grid.Row='4' Background='Transparent' BorderThickness='0' Padding='0'
           ScrollViewer.HorizontalScrollBarVisibility='Disabled' ScrollViewer.VerticalScrollBarVisibility='Auto'
           VirtualizingPanel.IsVirtualizing='True' VirtualizingPanel.ScrollUnit='Pixel'
           VirtualizingPanel.VirtualizationMode='Recycling'>
    <ListBox.ItemContainerStyle>
      <Style TargetType='ListBoxItem'>
        <Setter Property='Template'>
          <Setter.Value><ControlTemplate TargetType='ListBoxItem'><ContentPresenter/></ControlTemplate></Setter.Value>
        </Setter>
      </Style>
    </ListBox.ItemContainerStyle>
    <ListBox.ItemTemplate>
      <DataTemplate>
        <Border Margin='0,0,4,10' Padding='13,12,15,12' CornerRadius='10' BorderThickness='1'>
          <Border.Style>
            <Style TargetType='Border'>
              <Setter Property='Background' Value='White'/>
              <Setter Property='BorderBrush' Value='#E4E8EF'/>
              <Style.Triggers>
                <DataTrigger Binding='{Binding Selected}' Value='True'>
                  <Setter Property='Background' Value='#F0F7FF'/>
                  <Setter Property='BorderBrush' Value='#86B4E5'/>
                </DataTrigger>
              </Style.Triggers>
            </Style>
          </Border.Style>
          <DockPanel>
          <CheckBox Tag='select' DockPanel.Dock='Left' VerticalAlignment='Top' Margin='0,1,2,0'
                    AutomationProperties.Name='{Binding Text}' IsChecked='{Binding Selected, Mode=TwoWay}'/>
          <StackPanel>
            <TextBlock Text='{Binding Text}' TextWrapping='Wrap' FontSize='16' Foreground='#162338'/>
            <DockPanel Margin='0,10,0,0'>
              <StackPanel DockPanel.Dock='Right' Orientation='Horizontal' VerticalAlignment='Bottom' Margin='8,0,0,0'>
                <Button Tag='restore' Content='恢复' Background='#E6F1FF' Foreground='#165DA8' Margin='0,0,8,0'/>
                <Button Tag='ask' Content='删除' Foreground='#A8333F'/>
              </StackPanel>
              <StackPanel>
                <DockPanel>
                  <Ellipse Width='10' Height='10' Margin='0,0,7,0' Fill='{Binding Dot}'/>
                  <TextBlock Text='{Binding Source}' Foreground='#455569' TextWrapping='Wrap'/>
                </DockPanel>
                <TextBlock Text='{Binding Time}' Foreground='#6F7C90' FontSize='13' Margin='0,3,0,0'/>
              </StackPanel>
            </DockPanel>
            <Border Background='#FFF0F0' CornerRadius='8' Margin='0,10,0,0' Padding='10,8' Visibility='{Binding Confirm}'>
              <DockPanel>
                <StackPanel DockPanel.Dock='Right' Orientation='Horizontal' VerticalAlignment='Center' Margin='8,0,0,0'>
                  <Button Content='取消' Tag='cancel' Background='White' Margin='0,0,8,0'/>
                  <Button Content='确认删除' Tag='delete' Foreground='White' Background='#B52E3C'/>
                </StackPanel>
                <TextBlock Text='删除后无法恢复。' VerticalAlignment='Center' TextWrapping='Wrap' Foreground='#962C38'/>
              </DockPanel>
            </Border>
          </StackPanel>
          </DockPanel>
        </Border>
      </DataTemplate>
    </ListBox.ItemTemplate>
  </ListBox>
  <TextBlock Grid.Row='4' x:Name='Empty' HorizontalAlignment='Center' VerticalAlignment='Center'
             TextWrapping='Wrap' Foreground='#65758C' FontSize='15'/>
</Grid>";
    }
}
