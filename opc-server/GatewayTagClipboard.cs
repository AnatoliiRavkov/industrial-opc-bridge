using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class TagGrid : DataGridView
{
    internal Action PasteRequested { get; set; }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.V) && !IsCurrentCellInEditMode && !ReadOnly && PasteRequested != null)
        {
            PasteRequested();
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }
}

internal sealed partial class GatewayForm
{
    private bool CanPasteTags => runtime == null && !busy && selected >= 0 && tags.CurrentCell != null;

    private void PasteTagClipboard()
    {
        if (!CanPasteTags) return;
        try
        {
            if (Clipboard.ContainsText()) PasteTagText(Clipboard.GetText());
        }
        catch (ExternalException)
        {
            status.Text = UiLanguage.T("Буфер обмена занят. Повтори вставку.", "The clipboard is busy. Try pasting again.");
        }
        catch (FormatException error) { status.Text = error.Message; }
    }

    private static IEnumerable<string[]> ClipboardRows(string text)
    {
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var rowStarted = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            rowStarted = true;
            if (ch == '"' && (quoted || cell.Length == 0 && index + 1 < text.Length))
            {
                if (quoted && index + 1 < text.Length && text[index + 1] == '"')
                {
                    cell.Append('"');
                    index++;
                }
                else quoted = !quoted;
            }
            else if (!quoted && ch is '\t' or '\r' or '\n')
            {
                row.Add(cell.ToString());
                cell.Clear();
                if (ch == '\t') continue;
                if (ch == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                yield return row.ToArray();
                row.Clear();
                rowStarted = false;
            }
            else cell.Append(ch);
        }
        if (quoted) throw new FormatException(UiLanguage.T("В буфере обмена строка с незакрытой кавычкой.", "The clipboard contains an unclosed quoted field."));
        if (rowStarted)
        {
            row.Add(cell.ToString());
            yield return row.ToArray();
        }
    }

    private void PasteTagText(string text)
    {
        if (!CanPasteTags || !tags.EndEdit()) return;
        var columns = tags.Columns.Cast<DataGridViewColumn>().Where(column => column.Visible)
            .OrderBy(column => column.DisplayIndex).ToArray();
        var wholeRows = tags.SelectedRows.Count > 0;
        var rowIndex = wholeRows ? tags.SelectedRows.Cast<DataGridViewRow>().Min(row => row.Index) : tags.CurrentCell.RowIndex;
        var columnIndex = wholeRows ? 0 : Array.IndexOf(columns, tags.CurrentCell.OwningColumn);
        if (columnIndex < 0) return;
        var rows = tags.Rows.Cast<DataGridViewRow>().Where(row => row.Visible && !row.IsNewRow && row.Index >= rowIndex).ToArray();
        var pending = ClipboardRows(text).Select(row => row.Take(columns.Length - columnIndex).Select((value, offset) =>
        {
            var column = columns[columnIndex + offset];
            return (column, value: column.ReadOnly ? null : PasteCellValue(column, value));
        }).ToArray()).ToArray();
        var names = new HashSet<string>(tags.Rows.Cast<DataGridViewRow>()
            .Select(row => Convert.ToString(row.Cells["Name"].Value)), StringComparer.OrdinalIgnoreCase);
        foreach (var name in pending.SelectMany(row => row).Where(cell => cell.column.Name == "Name"))
            names.Add(Convert.ToString(name.value));
        var nextName = 1;
        var written = 0;
        for (var index = 0; index < pending.Length; index++)
        {
            if (pending[index].All(cell => cell.column.ReadOnly)) continue;
            DataGridViewRow row;
            if (index < rows.Length) row = rows[index];
            else
            {
                string name;
                do { name = $"Tag{nextName++}"; } while (!names.Add(name));
                row = tags.Rows[AppendTagRow(new TagConfiguration { Name = name, Table = ActiveTable })];
            }
            foreach (var cell in pending[index])
            {
                if (cell.column.ReadOnly) continue;
                row.Cells[cell.column.Index].Value = cell.value;
                written++;
            }
        }
        FilterTags();
        status.Text = UiLanguage.T($"Вставлено ячеек: {written}.", $"Cells pasted: {written}.");
    }

    private static object PasteCellValue(DataGridViewColumn column, string text)
    {
        if (column is DataGridViewCheckBoxColumn)
        {
            var value = text.Trim();
            if (value == "" || value == "0") return false;
            if (value == "1") return true;
            if (bool.TryParse(value, out var flag)) return flag;
        }
        else if (column is DataGridViewComboBoxColumn options)
        {
            var value = text.Trim();
            if (value.Length == 0) return "Auto";
            foreach (var option in options.Items)
                if (string.Equals(Convert.ToString(option), value, StringComparison.OrdinalIgnoreCase)) return option;
        }
        else return text;
        throw new FormatException(UiLanguage.T($"«{text}» не подходит для столбца «{column.HeaderText}».",
            $"“{text}” is not a valid value for “{column.HeaderText}”."));
    }
}
