using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private static readonly Color ErrorRow = Color.FromArgb(255, 225, 227);
    private static readonly Color DuplicateRow = Color.FromArgb(255, 240, 188);
    private static readonly Color SelectedErrorRow = Color.FromArgb(244, 163, 172);
    private static readonly Color SelectedDuplicateRow = Color.FromArgb(236, 196, 94);
    private readonly HashSet<int> duplicateRows = new();
    private bool warningRefreshPending;

    private void WireTagWarnings()
    {
        Shown += (_, _) => RefreshTagWarnings();
        tags.RowsAdded += (_, _) => QueueTagWarnings();
        tags.RowsRemoved += (_, _) => QueueTagWarnings();
        tags.CellValueChanged += (_, e) =>
        {
            if (e.ColumnIndex >= 0 && tags.Columns[e.ColumnIndex].Name is "Name" or "Function" or "Address")
                QueueTagWarnings();
        };
    }

    private void QueueTagWarnings()
    {
        if (warningRefreshPending || !IsHandleCreated || IsDisposed) return;
        warningRefreshPending = true;
        BeginInvoke(new Action(RefreshTagWarnings));
    }

    private void RefreshTagWarnings()
    {
        warningRefreshPending = false;
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var addresses = new Dictionary<(int area, int address, int bit), int>();
        duplicateRows.Clear();
        void Record<TKey>(Dictionary<TKey, int> entries, TKey key, int index)
        {
            if (!entries.TryGetValue(key, out var earlier)) entries.Add(key, index);
            else { duplicateRows.Add(earlier); duplicateRows.Add(index); }
        }
        foreach (DataGridViewRow row in tags.Rows)
        {
            if (row.IsNewRow) continue;
            var name = Convert.ToString(row.Cells["Name"].Value).Trim();
            if (name.Length == 0) continue;
            Record(names, name, row.Index);
            if (TryTagAddressKey(row, out var key)) Record(addresses, key, row.Index);
        }
        foreach (DataGridViewRow row in tags.Rows)
            if (!row.IsNewRow) UpdateTagWarning(row);
    }

    private bool TryTagAddressKey(DataGridViewRow row, out (int area, int address, int bit) key)
    {
        key = default;
        var function = Convert.ToString(row.Cells["Function"].Value).Trim();
        var addressText = Convert.ToString(row.Cells["Address"].Value).Trim();
        int area;
        var maxBit = -1;
        McArea? mc = null;
        switch (SelectedProtocol)
        {
            case Iec104Driver.Protocol:
                if (!TagCsv.TryIecAddress(addressText, out var ioa)) return false;
                key = (0, ioa, -1);
                return true;
            case MbusDriver.Protocol:
                area = 0;
                break;
            case "S7":
                if (!TryS7Area(function, out var db, out var s7)) return false;
                area = s7 == S7Area.DB ? db : ushort.MaxValue + (int)s7;
                maxBit = 7;
                break;
            case "FINS/UDP":
                if (!TagCsv.TryFinsArea(function, out var fins)) return false;
                area = (int)fins;
                maxBit = 15;
                break;
            case McDriver.Protocol:
                if (!TagCsv.TryMcArea(function, out var memory)) return false;
                area = (int)memory;
                mc = memory;
                break;
            default:
                if (!int.TryParse(function, out area) || area < 1 || area > 4) return false;
                break;
        }
        if (!TagCsv.TryAddress(addressText, maxBit, out var address, out var bit, mc)) return false;
        key = (area, address, bit);
        return true;
    }

    private void UpdateTagWarning(DataGridViewRow row)
    {
        var quality = Convert.ToString(row.Cells["Quality"].Value);
        var failed = quality.Length > 0 && quality != "Good";
        var duplicate = duplicateRows.Contains(row.Index);
        var background = failed ? ErrorRow : duplicate ? DuplicateRow : Color.Empty;
        var selection = failed ? SelectedErrorRow : duplicate ? SelectedDuplicateRow : Color.Empty;
        if (row.DefaultCellStyle.BackColor != background) row.DefaultCellStyle.BackColor = background;
        if (row.DefaultCellStyle.SelectionBackColor != selection) row.DefaultCellStyle.SelectionBackColor = selection;
        var tip = duplicate ? UiLanguage.T("Повторяется имя или адрес тега.", "The tag name or address is duplicated.") : "";
        if (row.Cells["Name"].ToolTipText != tip) row.Cells["Name"].ToolTipText = tip;
    }
}
