using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private sealed class MeterObject
    {
        internal readonly ushort ClassId;
        internal readonly string Obis;
        internal MeterObject(ushort classId, string obis) { ClassId = classId; Obis = obis; }
        public override string ToString() => $"{Obis}   ·   {Obis switch
        {
            "1.0.1.8.0.255" => UiLanguage.T("Активная энергия, потребление", "Active energy imported"),
            "1.0.32.7.0.255" => UiLanguage.T("Напряжение L1", "Phase L1 voltage"),
            "1.0.31.7.0.255" => UiLanguage.T("Ток L1", "Phase L1 current"),
            "0.0.96.1.0.255" => UiLanguage.T("Серийный номер", "Serial number"),
            _ => UiLanguage.T($"Регистр (класс {ClassId})", $"Register (class {ClassId})"),
        }}";
    }

    private void FindDlmsObjects()
    {
        if (SelectedProtocol != DlmsDriver.Protocol || runtime != null || busy || selected < 0) return;
        try
        {
            var device = ReadConnection(Array.Empty<TagConfiguration>());
            var existing = ReadTagGrid();
            var names = new HashSet<string>(existing.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
            var addresses = new HashSet<(ushort, string)>(existing.Where(tag => tag.Function == 2)
                .Select(tag => (tag.DataBlock, tag.DlmsObis)));
            using var dialog = new Form
            {
                Text = UiLanguage.T("Показания DLMS/COSEM", "DLMS/COSEM readings"),
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(565, 380), Font = Font,
            };
            var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
            var label = new Label { Dock = DockStyle.Top, Height = 65, Padding = new Padding(8),
                Text = UiLanguage.T("Читаю список объектов счётчика…", "Reading the meter object list…") };
            var add = new Button { Text = UiLanguage.T("Добавить выбранные", "Add selected"), AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
            var close = new Button { Text = UiLanguage.T("Закрыть", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 39, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(5) };
            footer.Controls.AddRange(new Control[] { close, add });
            dialog.Controls.AddRange(new Control[] { list, label, footer });
            dialog.CancelButton = close;
            list.ItemCheck += (_, args) => add.Enabled = args.NewValue == CheckState.Checked ||
                list.CheckedIndices.Cast<int>().Any(index => index != args.Index);
            dialog.Shown += async (_, _) =>
            {
                try
                {
                    var objects = await Task.Run(() =>
                    {
                        using var driver = new DlmsDriver(device);
                        driver.SetTimeout(device.TimeoutMs);
                        return driver.Discover().Distinct().Where(item => !addresses.Contains((item.ClassId, item.Obis)))
                            .Select(item => new MeterObject(item.ClassId, item.Obis)).ToArray();
                    });
                    if (dialog.IsDisposed) return;
                    list.Items.AddRange(objects);
                    label.Text = UiLanguage.T($"Доступных новых показаний: {objects.Length}. Отметь нужные строки.",
                        $"New readable objects: {objects.Length}. Select the readings to add.");
                }
                catch (Exception error)
                {
                    if (dialog.IsDisposed) return;
                    label.Text = UiLanguage.T("Список объектов недоступен. Тег можно добавить вручную.", "The object list is unavailable. You can add tags manually.")
                        + "\n" + error.GetBaseException().Message;
                }
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            foreach (MeterObject item in list.CheckedItems)
            {
                var baseName = "OBIS_" + item.Obis.Replace('.', '_');
                var name = baseName;
                for (var suffix = 2; !names.Add(name); suffix++) name = $"{baseName}_{suffix}";
                AppendTagRow(new TagConfiguration
                {
                    Name = name, Table = ActiveTable, DlmsObis = item.Obis, DataBlock = item.ClassId,
                    Function = 2, DataType = item.ClassId == 1 ? TagDataType.String : TagDataType.Float64,
                });
            }
            tagSearch.Clear();
            FilterTags();
        }
        catch (Exception error) when (error is FormatException || error is InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
