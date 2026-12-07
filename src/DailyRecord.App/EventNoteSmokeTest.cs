using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DailyRecord.Core;

namespace DailyRecord.App;

internal static partial class SmokeTest
{
    private static async Task VerifyEventNotes(HolidayService holidays, string output)
    {
        var clock = new PreviewClock();
        var today = clock.Today;
        using var store = new SqliteStore(Path.Combine(output, "event-notes-ui", Guid.NewGuid().ToString("N")));
        var service = new TaskService(store, clock);
        var ev = service.AddEvent("社区值班", "上周的交接安排", today.AddDays(-7), EventImportance.Normal, RepeatRule.Weekly);
        var previous = service.ForDate(today.AddDays(-7)).Single();
        clock.Today = today.AddDays(-7);
        service.ToggleCompleted(previous);
        clock.Today = today;
        service.RefreshDay();
        var current = service.ForDate(today).Single(t => t.ScheduledDate == today);
        service.EditEvent(current, current.Title, "", current.ScheduledDate, current.EventImportance, ev.Repeat,
            EditScope.ThisOccurrence, recurringNotes: new(new("上周的交接安排", []), new("今天和小林换班", [])));
        var window = new MainWindow(service, store, holidays, true) { Width = 1280, Height = 840, ShowInTaskbar = false };
        async Task Layout() => await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
        try
        {
            window.Show(); window.Navigate(PageKind.History); await Layout();
            Descendants(window).OfType<TextBox>().Single(t => Equals(t.ToolTip, "搜索所有日期的标题和备注")).Text = ev.Title;
            await Layout();
            window.ItemEditorPresenter = dialog =>
            {
                Exception? error = null;
                dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        var shared = Descendants(dialog).OfType<TextBox>().Single(t => Equals(t.Tag, "item-notes"));
                        var local = Descendants(dialog).OfType<TextBox>().Single(t => Equals(t.Tag, "occurrence-note"));
                        if (!shared.IsVisible || !local.IsVisible || shared.Text != "上周的交接安排")
                            throw new InvalidOperationException("已完成场次的双层备注没有显示。");
                        shared.Text = "交接前先核对当天的物资清单。";
                        local.Text = "上周已归还钥匙。";
                        var scroller = Descendants(dialog).OfType<ScrollViewer>().Single(s => Equals(s.Tag, "item-form-scroll"));
                        scroller.ScrollToEnd();
                        dialog.UpdateLayout();
                        Render((FrameworkElement)dialog.Content, 580, 840, Path.Combine(output, "event-notes-editor.png"));
                        FindButton(dialog, "item-save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex) { error = ex; dialog.Close(); }
                }, DispatcherPriority.ContextIdle);
                var result = dialog.ShowDialog(); if (error is not null) throw error; return result;
            };
            var menu = FindButton(window, "more:" + previous.Id).ContextMenu!;
            menu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.Navigate(PageKind.Today); await Layout();
            var texts = Descendants(window).OfType<TextBlock>().Select(t => t.Text).ToArray();
            if (!texts.Contains("交接前先核对当天的物资清单。") || !texts.Contains("今天和小林换班") ||
                texts.Contains("上周已归还钥匙。") || previous.Notes != "上周的交接安排")
                throw new InvalidOperationException("历史入口保存后，今日或已完成场次的备注显示错误。");
            ((ScrollViewer)window.FindName("PageScroller")).ScrollToEnd();
            await Layout();
            Render((FrameworkElement)window.Content, 1280, 840, Path.Combine(output, "event-notes-today.png"));
            File.WriteAllText(Path.Combine(output, "event-notes-result.txt"), "PASS: edit from a completed session, verify both notes in today's list and preserve history.");
        }
        finally { window.Close(); }
    }
}
