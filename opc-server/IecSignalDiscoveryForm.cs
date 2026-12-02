using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class IecSignalDiscoveryForm : Form
{
    private readonly DeviceConfiguration device;
    private readonly Label info = new() { Dock = DockStyle.Top, Height = 50, Padding = new Padding(10, 7, 10, 0) };
    private readonly CheckedListBox list = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    private readonly Button add = new() { Text = UiLanguage.T("Добавить выбранные", "Add selected"), AutoSize = true, Enabled = false };
    private readonly Button selectAll = new() { Text = UiLanguage.T("Выбрать все", "Select all"), AutoSize = true, Enabled = false };
    private bool scanning;
    internal TagConfiguration[] SelectedSignals { get; private set; } = Array.Empty<TagConfiguration>();

    private sealed class Signal
    {
        internal int Address { get; }
        internal Iec104Driver.Point Point { get; }
        internal Signal(int address, Iec104Driver.Point point) { Address = address; Point = point; }
        public override string ToString() => $"IOA {Address}     {(Point.Value is bool ? "Boolean" : "Float64")}     {TagCodec.Display(Point.Value)}";
    }

    internal IecSignalDiscoveryForm(DeviceConfiguration device)
    {
        this.device = device;
        Text = UiLanguage.T("Поиск сигналов IEC-104", "Find IEC-104 signals");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(510, 320);
        ClientSize = new Size(590, 410);
        var cancel = new Button { Text = UiLanguage.T("Закрыть", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(6), FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.AddRange(new Control[] { cancel, add, selectAll });
        Controls.AddRange(new Control[] { list, info, footer });
        CancelButton = cancel;
        Shown += async (_, _) => await Scan();
        FormClosing += (_, e) => e.Cancel = scanning;
        selectAll.Click += (_, _) =>
        {
            for (var index = 0; index < list.Items.Count; index++) list.SetItemChecked(index, true);
        };
        list.ItemCheck += (_, e) => add.Enabled = e.NewValue == CheckState.Checked ||
            list.CheckedIndices.Cast<int>().Any(index => index != e.Index);
        add.Click += (_, _) =>
        {
            SelectedSignals = list.CheckedItems.Cast<Signal>().Select(signal => new TagConfiguration
            {
                Name = $"Signal_{signal.Address}", IecIoa = signal.Address,
                DataType = signal.Point.Value is bool ? TagDataType.Boolean : TagDataType.Float64,
            }).ToArray();
            DialogResult = DialogResult.OK;
        };
    }

    private async Task Scan()
    {
        scanning = true;
        info.Text = UiLanguage.T($"Подключение к {device.Endpoint}:{device.Port}. Общий опрос станции {device.IecStation}…",
            $"Connecting to {device.Endpoint}:{device.Port}. Interrogating station {device.IecStation}…");
        try
        {
            var result = await Task.Run(() =>
            {
                using var client = new Iec104Driver(device);
                client.SetTimeout(device.TimeoutMs);
                var signals = client.ReadInterrogation().OrderBy(entry => entry.Key)
                    .Select(entry => new Signal(entry.Key, entry.Value)).ToArray();
                return (signals, client.InterrogationFinished);
            });
            list.Items.AddRange(result.signals);
            selectAll.Enabled = result.signals.Length != 0;
            info.Text = result.signals.Length == 0
                ? UiLanguage.T("Сигналы не получены. Проверь общий адрес станции (CA) и поддерживает ли она общий опрос.",
                    "No signals received. Check the station common address (CA) and whether it supports general interrogation.")
                : result.InterrogationFinished
                    ? UiLanguage.T("Отметь сигналы, которые нужно добавить в текущую таблицу.",
                        "Check the signals you want to add to the current table.")
                    : UiLanguage.T("Станция не подтвердила завершение опроса. Ниже показаны полученные сигналы.",
                        "The station did not confirm interrogation completion. Signals received so far are listed below.");
        }
        catch (Exception error) { info.Text = error.GetBaseException().Message; }
        finally { scanning = false; }
    }
}
