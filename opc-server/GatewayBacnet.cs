using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void FindNetworkObjects()
    {
        try
        {
            var device = ReadConnection(Array.Empty<TagConfiguration>());
            var bacnet = device.Mode == BacnetIpDriver.Protocol;
            var existing = ReadTagGrid();
            var addresses = new HashSet<string>(existing.Select(tag => tag.Symbol), StringComparer.OrdinalIgnoreCase);
            var discoveredTags = new Dictionary<string, TagConfiguration>(StringComparer.Ordinal);
            using var dialog = new Form { Text = device.Mode,
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(490, 380), Font = Font };
            var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
            var report = new Label { Dock = DockStyle.Top, Height = 55, Padding = new Padding(8),
                Text = UiLanguage.T("Запрашиваю список объектов по указанному IP…", "Reading the object list at the configured IP…") };
            var add = new Button { Text = UiLanguage.T("Добавить выбранные", "Add selected"), AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = UiLanguage.T("Закрыть", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 39, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(5) };
            buttons.Controls.AddRange(new Control[] { cancel, add });
            dialog.Controls.AddRange(new Control[] { list, report, buttons });
            dialog.CancelButton = cancel;
            list.ItemCheck += (_, args) => add.Enabled = args.NewValue == CheckState.Checked ||
                list.CheckedIndices.Cast<int>().Any(index => index != args.Index);
            dialog.Shown += async (_, _) =>
            {
                try
                {
                    var discovered = await Task.Run(() =>
                    {
                        if (device.Mode == SiemensUaDriver.Protocol)
                        {
                            using var ua = new SiemensUaDriver(device);
                            ua.SetTimeout(device.TimeoutMs);
                            return (Device: device.Name, Objects: ua.Browse().GetAwaiter().GetResult());
                        }
                        if (device.Mode == LogixDriver.Protocol)
                        {
                            using var logix = new LogixDriver(device);
                            logix.SetTimeout(device.TimeoutMs);
                            return (Device: device.Name, Objects: logix.Discover());
                        }
                        if (device.Mode == AdsDriver.Protocol)
                        {
                            using var ads = new AdsDriver(device);
                            ads.SetTimeout(device.TimeoutMs);
                            return (Device: device.Name, Objects: ads.DiscoverSymbols());
                        }
                        if (!bacnet)
                        {
                            using var mms = new Iec61850Driver(device);
                            mms.SetTimeout(device.TimeoutMs);
                            return (Device: device.Name, Objects: mms.Discover().Select(symbol =>
                                new TagConfiguration { Symbol = symbol, DataType = TagDataType.Float64 }).ToArray());
                        }
                        using var driver = new BacnetIpDriver(device);
                        driver.SetTimeout(device.TimeoutMs);
                        var found = driver.Discover();
                        return (Device: found.Instance.ToString(), Objects: found.Objects.Select(symbol => new TagConfiguration
                        {
                            Symbol = symbol, DataType = symbol.StartsWith("B", StringComparison.Ordinal) ? TagDataType.Boolean : TagDataType.Float64,
                        }).ToArray());
                    });
                    if (!dialog.Visible) return;
                    foreach (var tag in discovered.Objects.Where(tag => !addresses.Contains(tag.Symbol)))
                    {
                        var label = $"{tag.Symbol}   ·   {tag.DataType}";
                        if (discoveredTags.ContainsKey(label)) continue;
                        discoveredTags.Add(label, tag);
                        list.Items.Add(label);
                    }
                    report.Text = UiLanguage.T($"Устройство {discovered.Device}. Новых объектов: {discoveredTags.Count}.",
                        $"Device {discovered.Device}. New objects: {discoveredTags.Count}.");
                }
                catch (Exception error)
                {
                    if (dialog.Visible) report.Text = error.GetBaseException().Message;
                }
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            AppendNetworkTags(list.CheckedItems.Cast<string>().Select(label => discoveredTags[label]), existing);
        }
        catch (Exception error) when (error is FormatException || error is InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void AppendNetworkTags(IEnumerable<TagConfiguration> incoming, TagConfiguration[] existing)
    {
        var addresses = new HashSet<string>(existing.Select(tag => tag.Symbol), StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(existing.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var tag in incoming)
        {
            if (!addresses.Add(tag.Symbol)) continue;
            var baseName = new string((string.IsNullOrWhiteSpace(tag.Name) ? tag.Symbol : tag.Name).Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
            tag.Name = baseName;
            for (var suffix = 2; !names.Add(tag.Name); suffix++) tag.Name = $"{baseName}_{suffix}";
            tag.Table = ActiveTable;
            AppendTagRow(tag);
        }
        tagSearch.Clear();
        FilterTags();
    }
}
