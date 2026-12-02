using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void ChooseMmsReportBlock()
    {
        var device = ReadConnection(Array.Empty<TagConfiguration>());
        using var window = new Form { Text = "IEC 61850 RCB", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(730, 375), Font = Font };
        var list = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        var members = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        var statusLabel = new Label { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8), AutoEllipsis = true };
        var use = new Button { Dock = DockStyle.Bottom, Height = 34, Enabled = false, DialogResult = DialogResult.OK,
            Text = UiLanguage.T("Выбрать блок и проверить теги", "Select block and check tags") };
        window.Controls.AddRange(new Control[] { members, use, statusLabel, list });
        string[] available = null;
        var selectedBlock = "";
        window.Shown += async (_, _) =>
        {
            try
            {
                var references = await Task.Run(() =>
                {
                    using var driver = new Iec61850Driver(device);
                    driver.SetTimeout(device.TimeoutMs);
                    return driver.FindReportBlocks();
                });
                if (!window.Visible) return;
                list.Items.AddRange(references);
                if (references.Length > 0) list.SelectedIndex = 0;
                else statusLabel.Text = UiLanguage.T("Блоки отчётов не найдены.", "No report blocks found.");
            }
            catch (Exception error) { if (window.Visible) statusLabel.Text = error.GetBaseException().Message; }
        };
        list.SelectedIndexChanged += async (_, _) =>
        {
            var reference = (string)list.SelectedItem;
            use.Enabled = false;
            available = null;
            members.Items.Clear();
            try
            {
                var info = await Task.Run(() =>
                {
                    using var driver = new Iec61850Driver(device);
                    driver.SetTimeout(device.TimeoutMs);
                    return driver.InspectReportBlock(reference);
                });
                if (!window.Visible || !Equals(reference, list.SelectedItem)) return;
                members.Items.AddRange(info.Members);
                available = info.Members;
                selectedBlock = reference;
                statusLabel.Text = info.Dataset + (info.Enabled ? UiLanguage.T(" · блок занят", " · block in use") : "");
                use.Enabled = !info.Enabled;
            }
            catch (Exception error) { if (window.Visible && Equals(reference, list.SelectedItem)) statusLabel.Text = error.GetBaseException().Message; }
        };
        if (window.ShowDialog(this) != DialogResult.OK || available == null) return;
        mmsReport.Text = selectedBlock;
        var addresses = new HashSet<string>(available.Select(Iec61850Driver.ReportSymbol), StringComparer.Ordinal);
        var missing = 0;
        foreach (DataGridViewRow row in tags.Rows)
        {
            const string key = "MmsFromReport";
            if (row.IsNewRow) continue;
            var absent = row.Cells[key].Value is true &&
                !addresses.Contains(Iec61850Driver.ReportSymbol(Convert.ToString(row.Cells["Address"].Value)));
            row.Cells[key].ErrorText = absent ? UiLanguage.T("Атрибут отсутствует в наборе данных RCB.", "Attribute is missing from the RCB dataset.") : "";
            if (absent) missing++;
        }
        status.Text = UiLanguage.T($"RCB выбран. Тегов вне набора данных: {missing}.", $"RCB selected. Tags missing from dataset: {missing}.");
    }
}
