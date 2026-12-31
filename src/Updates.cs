using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeskNotes
{
    internal sealed partial class Board
    {
        UpdateWindow updateWindow;
        CancellationTokenSource updateRequest;

        internal void CheckForUpdates()
        {
            if (disposed) return;
            if (updateWindow != null)
            {
                updateWindow.Activate();
                return;
            }
            if (updateRequest != null) return;
            var window = new UpdateWindow();
            updateWindow = window;
            window.Closed += (s,e) => {
                updateWindow = null;
                updateRequest?.Cancel();
            };
            window.Show();
            RunUpdate(window);
        }

        internal bool SaveBeforeUpdate(out string reason)
        {
            if (editors.Count != 0)
            {
                reason = "请先保存或关闭正在编辑的到期提醒，再点击「检查更新」。";
                return false;
            }
            if (!FinishEditing())
            {
                reason = "便签未能保存，已停止更新。请保存成功后重试。";
                return false;
            }
            reason = null;
            return true;
        }

        async void RunUpdate(UpdateWindow window)
        {
            var request = new CancellationTokenSource();
            updateRequest = request;
            var token = request.Token;
            Action<string> progress = text => window.Dispatcher.InvokeAsync(() => {
                if (!token.IsCancellationRequested && window == updateWindow) window.ShowStep(text);
            });
            try
            {
                using (var session = new UpdateSession())
                {
                    Version version = await Task.Run(() => UpdateSource.Fetch(AppInfo.Version,
                        session.DirectoryPath, progress, token, session.AcceptHashes), token);
                    token.ThrowIfCancellationRequested();
                    if (version == null)
                    {
                        window.Finish("当前已是最新版", AppInfo.Name + " " + AppInfo.DisplayVersion);
                        return;
                    }
                    string reason;
                    if (!SaveBeforeUpdate(out reason))
                    {
                        window.Finish("更新已暂停", reason);
                        return;
                    }
                    window.ShowStep("正在准备更新至 v" + version + "…");
                    await Task.Run(() => session.Prepare(version, token), token);
                    token.ThrowIfCancellationRequested();
                    // No await between committing the user's latest edits and shutting down.
                    if (!SaveBeforeUpdate(out reason))
                    {
                        window.Finish("更新已暂停", reason);
                        return;
                    }
                    session.Commit();
                    Dispose();
                    Application.Current.Shutdown();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!disposed && window == updateWindow && !token.IsCancellationRequested)
                    window.Finish("检查或更新失败", ex.Message);
            }
            finally
            {
                updateRequest = null;
                request.Dispose();
            }
        }
    }

    internal sealed class UpdateWindow : Window
    {
        readonly TextBlock title = new TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock detail = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0,8,0,16), Foreground = Brushes.DarkSlateGray };
        readonly ProgressBar bar = new ProgressBar { Height = 4, IsIndeterminate = true,
            Margin = new Thickness(0,0,0,18) };
        readonly Button close = new Button { Content = "取消", MinWidth = 82, Height = 30,
            HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };

        internal UpdateWindow()
        {
            Title = "检查更新 · " + AppInfo.Name;
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
            FontSize = 14;
            Width = 408;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            var panel = new StackPanel { Margin = new Thickness(24,20,24,18) };
            panel.Children.Add(title);
            panel.Children.Add(detail);
            panel.Children.Add(bar);
            panel.Children.Add(close);
            Content = panel;
            close.Click += (s,e) => Close();
            ShowStep("正在检查更新…");
        }

        internal void ShowStep(string step)
        {
            if (bar.Visibility != Visibility.Visible) return;
            title.Text = step;
            detail.Text = "当前版本 " + AppInfo.DisplayVersion + "。发现新版后将自动更新并重新打开" + AppInfo.Name + "。";
        }

        internal void Finish(string heading, string message)
        {
            bar.IsIndeterminate = false;
            bar.Visibility = Visibility.Collapsed;
            title.Text = heading;
            detail.Text = message;
            close.Content = "确定";
            close.IsDefault = true;
        }
    }
}
