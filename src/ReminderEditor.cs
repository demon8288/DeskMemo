using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace DeskNotes
{
    internal sealed class ReminderEditor : Window
    {
        readonly Func<DateTime?, bool> apply;
        readonly System.Windows.Controls.Calendar calendar;
        readonly TextBox hour, minute;
        readonly TextBlock date, error;

        internal ReminderEditor(string taskText, DateTime? dueUtc, Func<DateTime?, bool> apply)
        {
            this.apply = apply;
            Title = "到期提醒 · " + AppInfo.Name;
            Width = Math.Min(464, SystemParameters.WorkArea.Width);
            MaxHeight = SystemParameters.WorkArea.Height;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
            FontSize = 14;
            UseLayoutRounding = true;
            Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));

            var root = (FrameworkElement)XamlReader.Parse(Layout);
            Content = root;
            ((TextBlock)root.FindName("Task")).Text = taskText;
            calendar = (System.Windows.Controls.Calendar)root.FindName("Day");
            hour = (TextBox)root.FindName("Hour");
            minute = (TextBox)root.FindName("Minute");
            date = (TextBlock)root.FindName("DateLabel");
            error = (TextBlock)root.FindName("Error");
            calendar.SelectedDatesChanged += (s,e) => {
                date.Text = calendar.SelectedDate?.ToString("yyyy-MM-dd ddd", CultureInfo.GetCultureInfo("zh-CN")) ?? "请选择日期";
                error.Text = "";
            };
            // Release the calendar's mouse capture so one click on Save is sufficient.
            calendar.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((s,e) => {
                if (calendar.IsMouseCaptureWithin) Mouse.Capture(null);
            }), true);
            ConfigureTime(hour,24);
            ConfigureTime(minute,60);
            ((Button)root.FindName("TenMinutes")).Click += (s,e) => SelectTime(DateTime.UtcNow.AddMinutes(10).ToLocalTime());
            ((Button)root.FindName("OneHour")).Click += (s,e) => SelectTime(DateTime.UtcNow.AddHours(1).ToLocalTime());
            ((Button)root.FindName("Tomorrow")).Click += (s,e) => SelectTime(DateTime.Today.AddDays(1).AddHours(9));
            ((Button)root.FindName("Save")).Click += (s,e) => Save();
            ((Button)root.FindName("Cancel")).Click += (s,e) => Close();
            var remove = (Button)root.FindName("Remove");
            remove.Visibility = dueUtc.HasValue ? Visibility.Visible : Visibility.Collapsed;
            remove.Click += (s,e) => Apply(null);
            SelectTime((dueUtc ?? DateTime.UtcNow.AddMinutes(10)).ToLocalTime());
        }

        void ConfigureTime(TextBox field, int limit)
        {
            field.PreviewMouseLeftButtonDown += (s,e) => {
                if (!field.IsKeyboardFocusWithin && field.Focus()) e.Handled = true;
            };
            field.GotKeyboardFocus += (s,e) => field.SelectAll();
            field.TextChanged += (s,e) => error.Text = "";
            field.PreviewKeyDown += (s,e) => {
                if (e.Key != Key.Up && e.Key != Key.Down) return;
                int value;
                int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
                field.Text = ((value + limit + (e.Key == Key.Up ? 1 : -1)) % limit).ToString("00");
                field.SelectAll();
                e.Handled = true;
            };
        }

        void SelectTime(DateTime local)
        {
            calendar.DisplayMode = CalendarMode.Month;
            calendar.SelectedDate = calendar.DisplayDate = local.Date;
            hour.Text = local.ToString("HH", CultureInfo.InvariantCulture);
            minute.Text = local.ToString("mm", CultureInfo.InvariantCulture);
            error.Text = "";
        }

        void Save()
        {
            if (!calendar.SelectedDate.HasValue || calendar.DisplayMode != CalendarMode.Month)
            {
                error.Text = "请在日历中选择提醒日期。";
                return;
            }
            int h, m;
            if (!int.TryParse(hour.Text, NumberStyles.None, CultureInfo.InvariantCulture, out h) || h > 23 ||
                !int.TryParse(minute.Text, NumberStyles.None, CultureInfo.InvariantCulture, out m) || m > 59)
            {
                error.Text = "请输入 00 至 23 的小时和 00 至 59 的分钟。";
                return;
            }
            var local = DateTime.SpecifyKind(calendar.SelectedDate.Value.Date, DateTimeKind.Unspecified)
                .AddHours(h).AddMinutes(m);
            if (TimeZoneInfo.Local.IsInvalidTime(local))
            {
                error.Text = "本地时区没有这个时间，请重新选择。";
                return;
            }
            var utc = local.ToUniversalTime();
            if (utc <= DateTime.UtcNow)
            {
                error.Text = "这个时间已过，请选择未来的日期和时间。";
                return;
            }
            Apply(utc);
        }

        void Apply(DateTime? utc)
        {
            if (apply(utc)) Close();
            else error.Text = "提醒未保存。请检查便签的保存状态后重试。";
        }

        private const string Layout = @"
<ScrollViewer xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
              xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Background='#F5F7FA' VerticalScrollBarVisibility='Auto'>
  <StackPanel Margin='20,16,20,18'>
    <StackPanel.Resources>
      <Style TargetType='Button'>
        <Setter Property='Foreground' Value='#255D99'/>
        <Setter Property='Background' Value='#E4EEFC'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='Height' Value='36'/>
        <Setter Property='Padding' Value='12,0'/>
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='Button'>
              <Border x:Name='Box' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'
                      BorderBrush='Transparent' BorderThickness='1' CornerRadius='7'>
                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#95ADC9'/></Trigger>
                <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#183B70'/></Trigger>
                <Trigger Property='IsPressed' Value='True'><Setter TargetName='Box' Property='Opacity' Value='0.7'/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style TargetType='TextBox'>
        <Setter Property='Width' Value='58'/>
        <Setter Property='Height' Value='44'/>
        <Setter Property='FontSize' Value='23'/>
        <Setter Property='MaxLength' Value='2'/>
        <Setter Property='TextAlignment' Value='Center'/>
        <Setter Property='VerticalContentAlignment' Value='Center'/>
        <Setter Property='InputMethod.IsInputMethodEnabled' Value='False'/>
        <Setter Property='Foreground' Value='#162942'/>
        <Setter Property='BorderBrush' Value='#A9BBCF'/>
      </Style>
    </StackPanel.Resources>
    <TextBlock x:Name='Task' TextTrimming='CharacterEllipsis' TextWrapping='Wrap' MaxHeight='54'
               FontSize='18' FontWeight='SemiBold' Foreground='#19263A' Margin='0,0,0,14'/>
    <UniformGrid Columns='3' Margin='-4,0,-4,12'>
      <Button x:Name='TenMinutes' Content='10 分钟后' Margin='4,0'/>
      <Button x:Name='OneHour' Content='1 小时后' Margin='4,0'/>
      <Button x:Name='Tomorrow' Content='明天 09:00' Margin='4,0'/>
    </UniformGrid>
    <Border Background='White' BorderBrush='#E1E7EF' BorderThickness='1' CornerRadius='10' Padding='12'>
      <Grid>
        <Grid.ColumnDefinitions><ColumnDefinition Width='1.15*'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
        <Viewbox Stretch='Uniform'>
          <Calendar x:Name='Day' Language='zh-CN' FirstDayOfWeek='Monday' BorderThickness='0'
                    AutomationProperties.Name='提醒日期'/>
        </Viewbox>
        <StackPanel Grid.Column='1' VerticalAlignment='Center' HorizontalAlignment='Center'>
          <TextBlock x:Name='DateLabel' Foreground='#28598E' FontWeight='SemiBold' HorizontalAlignment='Center'/>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' Margin='0,12,0,12'>
            <TextBox x:Name='Hour' AutomationProperties.Name='小时'/>
            <TextBlock Text=':' FontSize='22' Foreground='#526275' Margin='5,0' VerticalAlignment='Center'/>
            <TextBox x:Name='Minute' AutomationProperties.Name='分钟'/>
          </StackPanel>
          <TextBlock Text='本地时间 · 24 小时制' Foreground='#5D6C80' FontSize='13' HorizontalAlignment='Center'/>
          <TextBlock Text='可用 ↑ ↓ 调整数值' Foreground='#5D6C80' FontSize='13' HorizontalAlignment='Center' Margin='0,4,0,0'/>
        </StackPanel>
      </Grid>
    </Border>
    <TextBlock x:Name='Error' Foreground='#A52635' Margin='0,5,0,5' MinHeight='21' TextWrapping='Wrap'/>
    <DockPanel LastChildFill='False'>
      <Button x:Name='Remove' Content='取消提醒' DockPanel.Dock='Left' Background='#FFE8EB' Foreground='#A52C3B'/>
      <Button x:Name='Save' Content='保存提醒' DockPanel.Dock='Right' Background='#2067B7' Foreground='White' IsDefault='True'/>
      <Button x:Name='Cancel' Content='关闭' DockPanel.Dock='Right' Background='#E8ECF2' Foreground='#39495C' Margin='0,0,8,0' IsCancel='True'/>
    </DockPanel>
  </StackPanel>
</ScrollViewer>";
    }
}
