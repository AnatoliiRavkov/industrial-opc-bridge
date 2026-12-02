using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class DiagnosticsForm : Form
{
    private readonly Func<(string name, string mode, DeviceDiagnostics diagnostics)[]> devices;
    private readonly Timer refresh = new() { Interval = 500 };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };

    internal DiagnosticsForm(Func<(string name, string mode, DeviceDiagnostics diagnostics)[]> devices)
    {
        this.devices = devices;
        Text = UiLanguage.T("Диагностика устройств", "Device diagnostics");
        ClientSize = new Size(1010, 295);
        MinimumSize = new Size(720, 230);
        StartPosition = FormStartPosition.CenterParent;
        foreach (var column in new[]
        {
            ("Device", UiLanguage.T("Устройство", "Device"), 105f), ("Protocol", UiLanguage.T("Протокол", "Protocol"), 74f), ("State", UiLanguage.T("Последний результат", "Last result"), 130f),
            ("Reads", UiLanguage.T("Чтение", "Reads"), 55f), ("Writes", UiLanguage.T("Запись", "Write"), 55f), ("Errors", UiLanguage.T("Ошибки", "Errors"), 55f),
            ("Datagrams", "UDP FINS", 72f),
            ("Responses", UiLanguage.T("Ответы", "Responses"), 72f),
            ("Reconnects", UiLanguage.T("Переподкл.", "Reconnects"), 86f),
            ("S7", UiLanguage.T("S7, последний цикл", "S7, last cycle"), 142f),
            ("Report", UiLanguage.T("Подписка", "Subscription"), 116f),
            ("LastReport", UiLanguage.T("Уведомления", "Notifications"), 125f),
            ("Duration", UiLanguage.T("Операция, мс", "Operation, ms"), 85f), ("Success", UiLanguage.T("Последний успех", "Last success"), 132f), ("Error", UiLanguage.T("Последняя ошибка", "Last error"), 220f),
        })
        {
            var index = grid.Columns.Add(column.Item1, column.Item2);
            grid.Columns[index].FillWeight = column.Item3;
            grid.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
        }
        var note = new Label
        {
            Text = UiLanguage.T("Чтение и запись — попытки обмена. UDP FINS — фактически отправленные запросы с момента запуска.", "Reads and writes count attempts. UDP FINS counts requests sent since startup."),
            Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(7),
        };
        Controls.Add(grid);
        Controls.Add(note);
        refresh.Tick += (_, _) => UpdateRows();
        Shown += (_, _) => { UpdateRows(); refresh.Start(); };
    }

    private void UpdateRows()
    {
        var snapshot = devices();
        if (grid.Rows.Count != snapshot.Length)
        {
            grid.Rows.Clear();
            if (snapshot.Length > 0) grid.Rows.Add(snapshot.Length);
        }
        for (var index = 0; index < snapshot.Length; index++)
        {
            var (name, mode, diagnostics) = snapshot[index];
            var stats = diagnostics.Snapshot();
            var report = diagnostics.ReportSnapshot();
            var s7 = mode == "S7" ? diagnostics.S7Snapshot() : default;
            var row = grid.Rows[index];
            row.SetValues(name, mode, stats.state, stats.reads, stats.writes, stats.errors,
                mode == "FINS/UDP" ? diagnostics.FinsSent.ToString() : "—",
                stats.responses, stats.reconnects,
                mode == "S7" ? UiLanguage.T($"{s7.cycleRequests} запр. · {s7.cycleMs:0.0} мс", $"{s7.cycleRequests} req. · {s7.cycleMs:0.0} ms") : "—",
                report.state ?? "—", report.timestamp.HasValue ? $"{report.count} / {report.bad} · {report.timestamp:HH:mm:ss}" : "-",
                stats.reads + stats.writes == 0 ? "—" : stats.duration.ToString(),
                stats.success?.ToString("HH:mm:ss") ?? "—", stats.lastError ?? "");
            row.Cells["State"].Style.ForeColor = stats.state == UiLanguage.T("На связи", "Connected") ? Color.DarkGreen
                : stats.state == UiLanguage.T("Ожидание", "Waiting") ? SystemColors.ControlText : Color.Firebrick;
            row.Cells["Error"].ToolTipText = stats.lastError ?? "";
            row.Cells["Report"].ToolTipText = report.state ?? "";
            row.Cells["LastReport"].ToolTipText = UiLanguage.T("Всего / с плохим качеством · время последнего",
                "Total / bad quality · time of last notification");
            row.Cells["S7"].ToolTipText = mode != "S7" ? "" :
                UiLanguage.T($"Тегов на цикл: {s7.tags}. Запросов с запуска: {s7.requests}.",
                    $"Tags per cycle: {s7.tags}. Requests since start: {s7.requests}.") +
                (s7.fallbacks.Length == 0 ? "" : Environment.NewLine +
                    UiLanguage.T("Читаются по одному: ", "Individual reads: ") + string.Join(", ", s7.fallbacks));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) refresh.Dispose();
        base.Dispose(disposing);
    }
}
