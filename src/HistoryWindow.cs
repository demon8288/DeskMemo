using System;
using System.ComponentModel;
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
        private readonly Action<DoneItem> restore, delete;
        private readonly TextBox search;
        private readonly TextBlock count, empty;
        private readonly ListBox list;
        private Row pending;

        private sealed class Row : INotifyPropertyChanged
        {
            internal readonly DoneItem Item;
            public string Text { get { return Item.Text; } }
            public string Source { get { return string.IsNullOrWhiteSpace(Item.NoteTitle) ? "未命名便签" : Item.NoteTitle; } }
            public string Dot { get { return Colors[Item.Color]; } }
            public string Time { get { return Item.CompletedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"); } }
            public Visibility Confirm { get; private set; }
            public event PropertyChangedEventHandler PropertyChanged;

            internal Row(DoneItem item) { Item = item; Confirm = Visibility.Collapsed; }
            internal void Ask(bool value)
            {
                Confirm = value ? Visibility.Visible : Visibility.Collapsed;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Confirm"));
            }
        }

        public HistoryWindow(NotesData data, Action<DoneItem> restore, Action<DoneItem> delete)
        {
            this.data = data;
            this.restore = restore;
            this.delete = delete;
            Title = "已完成 · 桌面便签";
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
            root.AddHandler(Button.ClickEvent, new RoutedEventHandler(ClickAction));
            search.TextChanged += (s, e) => { Refresh(); if (list.Items.Count > 0) list.ScrollIntoView(list.Items[0]); };
            Loaded += (s, e) => search.Focus();
            Refresh();
        }

        public void Refresh()
        {
            pending = null;
            string query = search.Text.Trim();
            var rows = data.History.Where(d => query.Length == 0 ||
                    d.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                    d.NoteTitle.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                .OrderByDescending(d => d.CompletedUtc).Select(d => new Row(d)).ToList();
            list.ItemsSource = rows;
            count.Text = query.Length == 0 ? "共 " + rows.Count + " 条" : "找到 " + rows.Count + " 条";
            empty.Text = query.Length == 0 ? "勾选完成的事项会出现在这里" : "没有匹配的记录，试试其他关键词";
            empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (pending != null) { pending.Ask(false); pending = null; }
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
            if (Equals(button.Tag, "clear")) { search.Clear(); search.Focus(); return; }
            var row = button.DataContext as Row;
            if (row == null || !data.History.Contains(row.Item)) return;
            bool confirmed = row == pending;
            pending?.Ask(false);
            pending = null;
            switch (button.Tag as string)
            {
                case "restore": restore(row.Item); break;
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
                case "delete": if (confirmed) delete(row.Item); break;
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
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Grid.Resources>
  <Grid.RowDefinitions>
    <RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='*'/>
  </Grid.RowDefinitions>
  <DockPanel Margin='1,0,4,12'>
    <TextBlock x:Name='Count' Foreground='#58677B' DockPanel.Dock='Right' VerticalAlignment='Center'/>
    <TextBlock Text='完成记录' Foreground='#19263A' FontWeight='SemiBold' FontSize='21'/>
  </DockPanel>
  <Border Grid.Row='1' Background='White' BorderBrush='#DCE2E9' BorderThickness='1'
          Margin='0,0,4,14' CornerRadius='9' Padding='12,5,5,5'>
    <DockPanel>
      <Path DockPanel.Dock='Left' VerticalAlignment='Center' Stroke='#687589' StrokeThickness='1.6'
            Margin='0,0,10,0' Data='M13,7 A6,6 0 1 0 1,7 A6,6 0 1 0 13,7 M11.5,11.5 L16,16'/>
      <Button Tag='clear' Content='×' ToolTip='清空搜索' DockPanel.Dock='Right' FontSize='18'
              Padding='8,0' Background='White'/>
      <Grid>
        <TextBox x:Name='Search' BorderThickness='0' Background='Transparent' VerticalContentAlignment='Center'
                 Padding='0,1' Foreground='#19263A' FontSize='15' AutomationProperties.Name='搜索事项或便签名称'/>
        <TextBlock Text='搜索事项或便签名称' Foreground='#738196' IsHitTestVisible='False' VerticalAlignment='Center' Margin='2,0'>
          <TextBlock.Style>
            <Style TargetType='TextBlock'>
              <Setter Property='Visibility' Value='Collapsed'/>
              <Style.Triggers>
                <DataTrigger Binding='{Binding Text, ElementName=Search}' Value=''>
                  <Setter Property='Visibility' Value='Visible'/>
                </DataTrigger>
              </Style.Triggers>
            </Style>
          </TextBlock.Style>
        </TextBlock>
      </Grid>
    </DockPanel>
  </Border>
  <ListBox x:Name='Records' Grid.Row='2' Background='Transparent' BorderThickness='0' Padding='0'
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
        <Border Margin='0,0,4,10' Padding='15,12' Background='White' CornerRadius='10'
                BorderBrush='#E4E8EF' BorderThickness='1'>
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
        </Border>
      </DataTemplate>
    </ListBox.ItemTemplate>
  </ListBox>
  <TextBlock Grid.Row='2' x:Name='Empty' HorizontalAlignment='Center' VerticalAlignment='Center'
             TextWrapping='Wrap' Foreground='#65758C' FontSize='15'/>
</Grid>";
    }
}
