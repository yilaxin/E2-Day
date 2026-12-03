using System.Windows;
using System.Windows.Controls;
using DailyRecord.Core;

namespace DailyRecord.App;

public partial class MainWindow
{
    private void BuildSeriesDecisions(StackPanel parent)
    {
        var decisions = _service.SeriesDecisions().Where(e => _taskColorFilter is null || e.Color == _taskColorFilter).ToList();
        if (decisions.Count == 0) return;
        var body = Ui.Stack(Ui.Text("循环事件 · 续排", 16, bold: true));
        foreach (var ev in decisions)
        {
            var last = _service.DecisionDay(ev);
            var title = Ui.Text(ev.Title + (last == _service.Today ? " · 今天是最后一场" : " · 已到期待决定"), 13, bold: true);
            title.Margin = new Thickness(0, 12, 0, 4);
            var tasks = _service.State.Tasks.Where(t => t.EventId == ev.Id).ToList();
            var detail = Ui.Text($"{ev.StartDate:yyyy/M/d} 至 {last:yyyy/M/d} · 本段共 {ev.Series!.Count} 次 · 已完成 {tasks.Count(t => t.State == TaskState.Completed)} 次 · 已取消 {tasks.Count(t => t.State == TaskState.Cancelled)} 次", 11, Ui.Muted);
            var renew = Ui.Button("续排下一轮", () => OpenSeriesRenewal(ev)); renew.Tag = "series-renew:" + ev.Id;
            var finish = Ui.Button("结束系列", () => RunColorChange(() => _service.FinishSeries(ev)), quiet: true);
            finish.Tag = "series-finish:" + ev.Id;
            body.Children.Add(title); body.Children.Add(detail); body.Children.Add(Ui.Row(renew, finish));
        }
        parent.Children.Add(GlassCardBorder.Create(body, new Thickness(17)));
    }

    private void OpenSeriesRenewal(EventDefinition ev, Action? refresh = null)
    {
        DateOnly next;
        try { next = _service.NextSeriesStart(ev); }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "检查续排日期"); return; }
        var dialog = new Window { Owner = this, Title = "续排循环事件", Width = 450, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Style = (Style)Application.Current.FindResource(typeof(Window)) };
        var date = new DatePicker { SelectedDate = next.ToDateTime(TimeOnly.MinValue), DisplayDateEnd = new DateTime(2100, 12, 31) };
        var count = new TextBox { Text = ev.Series!.Count.ToString(), MaxLength = 5 };
        var preview = Ui.Text("", 12, Ui.Muted);
        var save = Ui.Button("确认续排", () => dialog.DialogResult = true, accent: true);
        EventDefinition? draft = null;
        void Update()
        {
            draft = null;
            try
            {
                if (date.SelectedDate is not { } start || !int.TryParse(count.Text, out var n)) throw new ArgumentException("请选择首场日期并输入正整数场次。");
                draft = _service.PreviewRenewal(ev, DateOnly.FromDateTime(start), n);
                preview.Text = $"首场 {draft.StartDate:yyyy/M/d}　→　末场 {draft.EndDate:yyyy/M/d}";
            }
            catch (ArgumentException ex) { preview.Text = ex.Message; }
            save.IsEnabled = draft is not null;
        }
        date.SelectedDateChanged += (_, _) => Update(); count.TextChanged += (_, _) => Update(); Update();
        var panel = Ui.Stack(Ui.Text(ev.Title, 18, bold: true), Ui.Label("下一轮首场日期"), date,
            Ui.Label("这一轮共安排几次"), count, preview, Ui.Row(Ui.Button("返回", () => dialog.DialogResult = false), save));
        panel.Margin = new Thickness(24); dialog.Content = panel;
        if (dialog.ShowDialog() == true && draft?.Series is { } series)
            RunColorChange(() => _service.RenewSeries(ev, draft.StartDate, series.Count), refresh);
    }
}
