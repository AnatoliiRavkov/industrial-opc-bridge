using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void FindIecSignals()
    {
        if (SelectedProtocol != Iec104Driver.Protocol || runtime != null || busy || selected < 0) return;
        try
        {
            var device = ReadConnection(Array.Empty<TagConfiguration>());
            using var dialog = new IecSignalDiscoveryForm(device);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var current = ReadTagGrid();
            var names = new HashSet<string>(current.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
            var addresses = new HashSet<int>(current.Select(tag => tag.IecIoa));
            var added = 0;
            foreach (var tag in dialog.SelectedSignals)
            {
                if (!addresses.Add(tag.IecIoa)) continue;
                var name = tag.Name;
                var suffix = 2;
                while (!names.Add(tag.Name)) tag.Name = $"{name}_{suffix++}";
                tag.Table = ActiveTable;
                AppendTagRow(tag);
                added++;
            }
            tagSearch.Clear();
            FilterTags();
            status.Text = UiLanguage.T($"Добавлено сигналов: {added}. Уже были в проекте: {dialog.SelectedSignals.Length - added}.",
                $"Signals added: {added}. Already in the project: {dialog.SelectedSignals.Length - added}.");
        }
        catch (Exception error) when (error is FormatException || error is InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
