using System;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void AddDeviceTags()
    {
        if (selected < 0 || runtime != null || busy || probingDevice) return;
        try
        {
            var device = GetConfiguration();
            var table = ActiveTable;
            TagConfiguration[] selectedTags;
            if (device.Mode == SiemensUaDriver.Protocol)
            {
                using var picker = new OpcUaTagImportForm(device, device.Tags, table) { Font = Font };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                selectedTags = picker.SelectedTags;
            }
            else if (device.Mode == "S7")
            {
                using var picker = new S7BatchForm(device, table) { Font = Font };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                selectedTags = picker.SelectedTags;
            }
            else
            {
                using var picker = new DeviceSetupForm(device, table) { Font = Font };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                selectedTags = picker.SelectedTags;
            }
            foreach (var tag in selectedTags) AppendTagRow(tag);
            tagSearch.Clear();
            FilterTags();
        }
        catch (Exception error) when (error is FormatException or InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}