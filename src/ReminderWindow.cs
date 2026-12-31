using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace DeskNotes
{
    // One non-activating alert at a time, even after a long presentation.
    internal sealed class ReminderWindow : Window
    {
        internal readonly Todo Item;
        readonly Note note;
        readonly TextBlock source, content, remaining, error;
        bool silent, snooze;

        internal ReminderWindow(Note note, Todo item, Func<DateTime?,bool> respond)
        {
            this.note = note;
            Item = item;
            Title = "到期提醒 · " + AppInfo.Name;
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
            FontSize = 14;
            UseLayoutRounding = true;
            SizeToContent = SizeToContent.Height;
            Width = Math.Min(366,SystemParameters.WorkArea.Width);
            var root = (Border)XamlReader.Parse(Layout);
            Content = root;
            source = (TextBlock)root.FindName("Source");
            content = (TextBlock)root.FindName("ContentText");
            remaining = (TextBlock)root.FindName("Remaining");
            error = (TextBlock)root.FindName("Error");
            ((Button)root.FindName("Snooze")).Click += (s,e) => { snooze = true; Close(); };
            ((Button)root.FindName("Acknowledge")).Click += (s,e) => Close();
            Left = Math.Max(SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Right - Width - 14);
            SizeChanged += (s,e) => {
                var area = SystemParameters.WorkArea;
                Top = Math.Max(area.Top, area.Bottom - ActualHeight - 14);
            };
            Closing += (s,e) => {
                if (silent || Dispatcher.HasShutdownStarted) return;
                DateTime? next = snooze ? DateTime.UtcNow.AddMinutes(10) : (DateTime?)null;
                snooze = false;
                if (!respond(next))
                {
                    error.Visibility = Visibility.Visible;
                    e.Cancel = true;
                }
            };
        }

        internal void UpdateText(int count)
        {
            source.Text = Item.DueUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm",
                CultureInfo.InvariantCulture) + "  ·  " + note.Title;
            content.Text = Item.Text;
            remaining.Text = count > 1 ? "另有 " + (count - 1) + " 条到期" : "";
        }

        // Hiding the board or completing a task must not acknowledge any alert.
        internal void Dismiss()
        {
            silent = true;
            Close();
        }

        private const string Layout = @"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Background='White' BorderBrush='#B3BBC7' BorderThickness='1' CornerRadius='14'>
  <StackPanel>
    <Border CornerRadius='13,13,0,0' Background='#FFECA1' Padding='18,12'>
      <DockPanel>
        <TextBlock x:Name='Remaining' DockPanel.Dock='Right' VerticalAlignment='Center' Foreground='#76571B'/>
        <Path Margin='0,0,9,0' VerticalAlignment='Center' Stroke='#664707' StrokeThickness='1.7'
              Data='M 17,9 A 8,8 0 1 1 1,9 A 8,8 0 1 1 17,9 M 9,4 L 9,9 13,11'/>
        <TextBlock Text='到期提醒' FontWeight='SemiBold' Foreground='#463205' FontSize='16'/>
      </DockPanel>
    </Border>
    <StackPanel Margin='18,15,18,16'>
      <TextBlock x:Name='Source' Foreground='#59697F' TextTrimming='CharacterEllipsis'/>
      <ScrollViewer MaxHeight='135' VerticalScrollBarVisibility='Auto' Margin='0,6,0,18'>
        <TextBlock x:Name='ContentText' TextWrapping='Wrap' Foreground='#19263A' FontSize='19' FontWeight='SemiBold'/>
      </ScrollViewer>
      <TextBlock x:Name='Error' Text='未能保存，请检查文件夹后重试。' Foreground='#AD2B3E'
                 Visibility='Collapsed' Margin='0,0,0,10' TextWrapping='Wrap'/>
      <UniformGrid Columns='2'>
        <UniformGrid.Resources>
          <Style TargetType='Button'>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Height' Value='36'/>
            <Setter Property='Template'>
              <Setter.Value>
                <ControlTemplate TargetType='Button'>
                  <Border x:Name='Box' Background='{TemplateBinding Background}' BorderBrush='Transparent'
                          BorderThickness='1' CornerRadius='7'>
                    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#7E95B8'/></Trigger>
                    <Trigger Property='IsPressed' Value='True'><Setter TargetName='Box' Property='Opacity' Value='0.75'/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </UniformGrid.Resources>
        <Button x:Name='Snooze' Content='10 分钟后提醒' Background='#EAF1FC' Foreground='#24558A' Margin='0,0,5,0'/>
        <Button x:Name='Acknowledge' Content='知道了' Background='#2067B7' Foreground='White' Margin='5,0,0,0'/>
      </UniformGrid>
    </StackPanel>
  </StackPanel>
</Border>";
    }
}
