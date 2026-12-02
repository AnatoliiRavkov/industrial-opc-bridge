using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class DlmsArchiveForm : Form
{
    private readonly ComboBox profile = new() { Width = 135, Text = "1.0.99.1.0.255" };
    private readonly DateTimePicker from = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd HH:mm", Width = 137, Value = DateTime.Today.AddDays(-6) };
    private readonly DateTimePicker until = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd HH:mm", Width = 137, Value = DateTime.Today.AddDays(1) };
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells };
    private readonly Label report = new() { Dock = DockStyle.Bottom, AutoEllipsis = true, Height = 37, Padding = new Padding(8) };
    private DlmsDriver.Archive archive;
    private bool busy;

    internal DlmsArchiveForm(DeviceConfiguration device)
    {
        Text = UiLanguage.T("Архив DLMS", "DLMS archive") + $" · {device.Name}";
        StartPosition = FormStartPosition.CenterParent;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(840, 430);
        MinimumSize = new Size(720, 290);
        var find = new Button { Name = "findProfiles", Text = UiLanguage.T("Найти профили", "Find profiles"), AutoSize = true };
        var read = new Button { Name = "readArchive", Text = UiLanguage.T("Прочитать", "Read"), AutoSize = true };
        var export = new Button { Text = UiLanguage.T("Экспорт CSV…", "Export CSV…"), AutoSize = true, Enabled = false };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 68, Padding = new Padding(7), AutoScroll = true };
        void Field(string caption, Control control)
        {
            toolbar.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(4, 8, 3, 0) });
            toolbar.Controls.Add(control);
        }
        Field("OBIS", profile);
        toolbar.Controls.Add(find);
        Field(UiLanguage.T("С", "From"), from);
        Field(UiLanguage.T("По", "To"), until);
        toolbar.Controls.AddRange(new Control[] { read, export });
        report.Text = UiLanguage.T("Выбери профиль и период по часам счётчика. Архив показывает значения в том виде, в каком их сохранил счётчик.",
            "Select a profile and a date range in meter time. Values are shown as stored by the meter.");
        Controls.AddRange(new Control[] { grid, report, toolbar });
        FormClosing += (_, e) => e.Cancel = busy;

        async Task Run<T>(Func<DlmsDriver, T> request, Action<T> display)
        {
            busy = true;
            toolbar.Enabled = false;
            report.Text = UiLanguage.T("Читаю данные со счётчика…", "Reading from the meter…");
            try
            {
                var result = await Task.Run(() =>
                {
                    using var driver = new DlmsDriver(device);
                    driver.SetTimeout(device.TimeoutMs);
                    return request(driver);
                });
                display(result);
            }
            catch (Exception error) { report.Text = error.GetBaseException().Message; }
            finally { toolbar.Enabled = true; busy = false; }
        }
        find.Click += async (_, _) => await Run(driver => driver.Discover(true).Select(item => item.Obis).Distinct().ToArray(), profiles =>
        {
            profile.Items.Clear();
            profile.Items.AddRange(profiles);
            if (profiles.Length > 0) profile.SelectedIndex = 0;
            report.Text = UiLanguage.T($"Профилей найдено: {profiles.Length}. OBIS можно ввести вручную.",
                $"Profiles found: {profiles.Length}. You can also enter the OBIS code.");
        });
        read.Click += async (_, _) =>
        {
            var obis = profile.Text.Trim();
            var start = from.Value;
            var end = until.Value;
            archive = null;
            export.Enabled = false;
            grid.Columns.Clear();
            await Run(driver => driver.ReadArchive(obis, start, end), result =>
            {
                archive = result;
                foreach (var caption in archive.Columns) grid.Columns.Add("", caption);
                if (archive.Rows.Length > 0)
                    grid.Rows.AddRange(archive.Rows.Select(values =>
                    {
                        var row = new DataGridViewRow();
                        row.CreateCells(grid, values);
                        return row;
                    }).ToArray());
                export.Enabled = true;
                report.Text = UiLanguage.T($"Строк за период: {archive.Rows.Length}.", $"Rows in range: {archive.Rows.Length}.");
            });
        };
        export.Click += (_, _) =>
        {
            using var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "dlms-archive.csv" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { Export(dialog.FileName, archive); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { report.Text = error.Message; }
        };
    }

    internal static void Export(string path, DlmsDriver.Archive archive)
    {
        string Quote(string field)
        {
            var trimmed = field.TrimStart();
            if (trimmed.Length > 0 && "=+-@".Contains(trimmed[0]) &&
                !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                field = "'" + field;
            return "\"" + field.Replace("\"", "\"\"") + "\"";
        }
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine(string.Join(";", archive.Columns.Select(Quote)));
        foreach (var row in archive.Rows) writer.WriteLine(string.Join(";", row.Select(Quote)));
    }
}
