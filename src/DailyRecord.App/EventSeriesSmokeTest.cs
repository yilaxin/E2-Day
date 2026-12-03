using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DailyRecord.Core;

namespace DailyRecord.App;

internal static partial class SmokeTest
{
    private static async Task VerifyEventSeries(HolidayService holidays, string output)
    {
        var clock = new PreviewClock();
        using var store = new SqliteStore(Path.Combine(output, "series-ui", Guid.NewGuid().ToString("N")));
        var service = new TaskService(store, clock);
        var window = new MainWindow(service, store, holidays, true) { Width = 1280, Height = 860, ShowInTaskbar = false };
        async Task Layout() => await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ContextIdle);
        try
        {
            window.Show(); await Layout();
            window.ItemEditorPresenter = dialog =>
            {
                Exception? error = null;
                dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        T Field<T>(string tag) where T : FrameworkElement => Descendants(dialog).OfType<T>().Single(e => Equals(e.Tag, tag));
                        Field<TextBox>("task-title").Text = "周末读书会";
                        Field<ComboBox>("item-repeat").SelectedIndex = (int)RepeatRule.Weekly;
                        Field<ComboBox>("series-limit").SelectedIndex = 1;
                        Field<TextBox>("series-count").Text = "3";
                        if (!Field<TextBlock>("item-preview").Text.Contains(clock.Today.AddDays(14).ToString("yyyy/M/d")))
                            throw new InvalidOperationException("编辑器末场预览错误。");
                        Render((FrameworkElement)dialog.Content, 580, 880, Path.Combine(output, "event-series-editor.png"));
                        FindButton(dialog, "item-save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex) { error = ex; dialog.Close(); }
                }, DispatcherPriority.ContextIdle);
                var saved = dialog.ShowDialog(); if (error != null) throw error; return saved;
            };
            var add = Descendants(window).OfType<Button>().Single(b => Equals(b.Content,"＋ 安排事件"));
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
            var ev = service.State.Events.Single();
            if (ev.Series?.Count != 3) throw new InvalidOperationException("安排事件未保存场次。");
            clock.Today = ev.EndDate!.Value.AddDays(5); service.RefreshDay(); window.Navigate(PageKind.Today); await Layout();
            var renew = FindButton(window, "series-renew:" + ev.Id);
            Exception? renewalError = null;
            _ = window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.Title == "续排循环事件");
                try
                {
                    var preview = Descendants(dialog).OfType<TextBlock>().Any(t => t.Text.Contains(ev.EndDate.Value.AddDays(7).ToString("yyyy/M/d")));
                    if (!preview) throw new InvalidOperationException("续排预览没有跳过空档。");
                    Descendants(dialog).OfType<Button>().Single(b => Equals(b.Content, "确认续排")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { renewalError = ex; dialog.Close(); }
            }, DispatcherPriority.ContextIdle);
            renew.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
            if (renewalError != null) throw renewalError;
            if (service.State.Events.Count != 2 || service.SeriesDecisions().Any()) throw new InvalidOperationException("续排后重复显示决定。");
            File.WriteAllText(Path.Combine(output, "series-result.txt"), "PASS: count editor, final-date preview, overdue card and renewal in the published window.");
        }
        finally { window.Close(); }
    }
}
