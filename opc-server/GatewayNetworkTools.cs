using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void FindBacnetDevices()
    {
        if (busy || runtime != null || probingDevice || !CommitDevice()) return;
        using var window = new Form { Text = "BACnet/IP", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(485, 320), Font = Font };
        var list = new ListBox { Dock = DockStyle.Fill };
        var hint = new Label { Text = UiLanguage.T("Поиск в локальной сети, UDP 47808…", "Searching the local network on UDP 47808…"), Dock = DockStyle.Top, Height = 35, Padding = new Padding(8) };
        var add = new Button { Text = UiLanguage.T("Добавить устройство", "Add device"), Dock = DockStyle.Bottom, Height = 34, Enabled = false, DialogResult = DialogResult.OK };
        window.Controls.AddRange(new Control[] { list, add, hint });
        (uint Instance, string Address, int Port)[] found = null;
        window.Shown += async (_, _) =>
        {
            try
            {
                found = await Task.Run(() => BacnetIpDriver.DiscoverLan(47808));
                if (!window.Visible) return;
                list.Items.AddRange(found.Select(item => $"Device {item.Instance}   ·   {item.Address}:{item.Port}").ToArray());
                hint.Text = UiLanguage.T($"Устройств найдено: {found.Length}.", $"Devices found: {found.Length}.");
                if (found.Length > 0) list.SelectedIndex = 0;
            }
            catch (Exception error) { if (window.Visible) hint.Text = error.GetBaseException().Message; }
        };
        list.SelectedIndexChanged += (_, _) => add.Enabled = list.SelectedIndex >= 0;
        if (window.ShowDialog(this) != DialogResult.OK) return;
        var item = found[list.SelectedIndex];
        var device = devices.FirstOrDefault(candidate => candidate.Mode == BacnetIpDriver.Protocol &&
            candidate.Endpoint == item.Address && candidate.Port == item.Port);
        if (device == null)
        {
            var baseName = $"BACnet_{item.Instance}";
            var name = baseName;
            for (var suffix = 2; devices.Any(candidate => candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++)
                name = $"{baseName}_{suffix}";
            device = new DeviceConfiguration { Name = name, Mode = BacnetIpDriver.Protocol, Endpoint = item.Address,
                Port = item.Port, Tags = Array.Empty<TagConfiguration>() };
            devices.Add(device);
        }
        RefreshDevices(devices.IndexOf(device));
    }

    private void ImportScl()
    {
        using var file = new OpenFileDialog { Filter = "IEC 61850 SCL (*.icd;*.cid;*.scd;*.scl;*.iid)|*.icd;*.cid;*.scd;*.scl;*.iid|XML (*.xml)|*.xml" };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            TagConfiguration[] incoming;
            try { incoming = SclTags.Load(file.FileName, ""); }
            catch (SclTags.IedSelectionException error)
            {
                var name = Microsoft.VisualBasic.Interaction.InputBox(error.Message, "IEC 61850 SCL").Trim();
                if (name.Length == 0) return;
                incoming = SclTags.Load(file.FileName, name);
            }
            var existing = ReadTagGrid();
            var addresses = existing.Select(tag => tag.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
            incoming = incoming.Where(tag => !addresses.Contains(tag.Symbol)).ToArray();
            if (incoming.Length > 0 && PreviewImport(incoming, Array.Empty<string>()))
                AppendNetworkTags(incoming, existing);
            else if (incoming.Length == 0)
                status.Text = UiLanguage.T("Новых скалярных атрибутов ST/MX нет.", "No new scalar ST/MX attributes.");
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "IEC 61850 SCL"); }
    }

    private void ShowMmsReports()
    {
        try
        {
            var device = ReadConnection(Array.Empty<TagConfiguration>());
            using var driver = new Iec61850Driver(device);
            driver.SetTimeout(device.TimeoutMs);
            using var window = new Form { Text = UiLanguage.T("Отчёты IEC 61850", "IEC 61850 reports"),
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(770, 390), Font = Font };
            var reference = new TextBox { Width = 365, Text = "IEDLD0/LLN0.RP.Report01" };
            var start = new Button { AutoSize = true, Text = UiLanguage.T("Подписаться", "Subscribe") };
            var controls = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(7) };
            controls.Controls.AddRange(new Control[] { new Label { Text = "RCB", AutoSize = true, Margin = new Padding(2, 7, 4, 0) }, reference, start });
            var log = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
            var hint = new Label { Dock = DockStyle.Bottom, Height = 37, Padding = new Padding(8), AutoEllipsis = true,
                Text = UiLanguage.T("Укажи свободный блок отчётов из конфигурации устройства.", "Enter an unused report control block from the device configuration.") };
            window.Controls.AddRange(new Control[] { log, hint, controls });
            var lines = new ConcurrentQueue<string>();
            using var timer = new Timer { Interval = 150 };
            timer.Tick += (_, _) =>
            {
                for (var i = 0; i < 200 && lines.TryDequeue(out var line); i++)
                {
                    if (log.Items.Count >= 2000) log.Items.RemoveAt(0);
                    log.Items.Add(line);
                }
            };
            IDisposable subscription = null;
            var connecting = false;
            window.FormClosing += (_, args) => args.Cancel = connecting;
            start.Click += async (_, _) =>
            {
                var rcb = reference.Text.Trim();
                connecting = true;
                controls.Enabled = false;
                try
                {
                    subscription = await Task.Run(() => driver.SubscribeReports(rcb, line =>
                    {
                        if (lines.Count < 4000) lines.Enqueue(line);
                    }));
                    hint.Text = UiLanguage.T("Подписка активна. Закрой окно, чтобы остановить её.", "Subscribed. Close this window to stop.");
                    timer.Start();
                }
                catch (Exception error) { hint.Text = error.GetBaseException().Message; controls.Enabled = true; }
                finally { connecting = false; }
            };
            try { window.ShowDialog(this); }
            finally { subscription?.Dispose(); }
        }
        catch (Exception error) { MessageBox.Show(this, error.GetBaseException().Message, "IEC 61850"); }
    }
}
