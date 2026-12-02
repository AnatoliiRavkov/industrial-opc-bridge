using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private bool HasTagDropDown(DataGridViewCell cell) => cell != null && !busy && runtime == null && !cell.ReadOnly &&
        cell.OwningColumn.Name == "Function";

    private static string ModbusFunctionLabel(int code) =>
        $"{ModbusFunctionLabels[code - 1]} {TagAddress.ModbusPrefix(code)}";

    private static Rectangle DropArrow(Rectangle cell) => new(cell.Right - 19, cell.Top + 2, 16, 13);

    private void WireTagEditors()
    {
        tags.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var cell = tags.Rows[e.RowIndex].Cells[e.ColumnIndex];
            var function = Drivers.IsModbus(SelectedProtocol) && cell.OwningColumn.Name == "Function";
            var active = tags.CurrentCellAddress == new Point(e.ColumnIndex, e.RowIndex);
            var arrow = active && HasTagDropDown(cell);
            if (!function && !arrow) return;
            var editing = active && tags.IsCurrentCellInEditMode;
            if (editing) return;
            e.Paint(e.ClipBounds, function ? e.PaintParts & ~DataGridViewPaintParts.ContentForeground : e.PaintParts);
            e.Handled = true;
            if (function)
            {
                var raw = Convert.ToString(e.Value) ?? "";
                var text = new Rectangle(e.CellBounds.Left + 4, e.CellBounds.Top, Math.Max(0, e.CellBounds.Width - (arrow ? 25 : 6)), e.CellBounds.Height);
                const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                var foreground = (e.State & DataGridViewElementStates.Selected) != 0
                    ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;
                TextRenderer.DrawText(e.Graphics, raw, e.CellStyle.Font, text, foreground, flags);
                if (int.TryParse(raw, out var code) && code >= 1 && code <= ModbusFunctionLabels.Length)
                {
                    var numberWidth = TextRenderer.MeasureText(e.Graphics, raw, e.CellStyle.Font, Size.Empty, TextFormatFlags.NoPadding).Width + 8;
                    text.X += numberWidth;
                    text.Width -= numberWidth;
                    if (text.Width > 0) TextRenderer.DrawText(e.Graphics, ModbusFunctionLabel(code), e.CellStyle.Font, text, Muted, flags);
                }
            }
            if (arrow)
            {
                var bounds = DropArrow(e.CellBounds);
                using var brush = new SolidBrush(Muted);
                e.Graphics.FillPolygon(brush, new[]
                {
                    new Point(bounds.Left + 4, bounds.Top + 5), new Point(bounds.Right - 4, bounds.Top + 5),
                    new Point(bounds.Left + bounds.Width / 2, bounds.Top + 9),
                });
            }
        };
        tags.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var cell = tags.CurrentCell;
            if (HasTagDropDown(cell) && DropArrow(tags.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, false)).Contains(e.Location))
                ShowTagDropDown(cell);
        };
        tags.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.F4 || !HasTagDropDown(tags.CurrentCell)) return;
            e.SuppressKeyPress = true;
            ShowTagDropDown(tags.CurrentCell);
        };
    }

    private ContextMenuStrip ShowTagDropDown(DataGridViewCell cell)
    {
        if (!HasTagDropDown(cell) || !tags.EndEdit()) return null;
        var below = tags.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, false).Location;
        below.Y += tags.Rows[cell.RowIndex].Height;
        var menu = new ContextMenuStrip();
        menu.Closed += (_, _) => tags.BeginInvoke(new Action(menu.Dispose));
        var current = Convert.ToString(cell.Value);
        void AddChoice(string value, string label)
        {
            var item = new ToolStripMenuItem(label)
            {
                Checked = string.Equals(value, current, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) => cell.Value = value;
            menu.Items.Add(item);
        }
        if (Drivers.IsModbus(SelectedProtocol))
        {
            for (var code = 1; code <= ModbusFunctionLabels.Length; code++)
                AddChoice(code.ToString(), $"{code}  ·  {ModbusFunctionLabel(code)}");
        }
        else if (SelectedProtocol == "S7")
        {
            var hasDb = TryS7Area(current, out var number, out var area) && area == S7Area.DB;
            var db = new ToolStripMenuItem(hasDb ? $"DB{number}…" : "DB…") { Checked = hasDb };
            var input = new ToolStripTextBox { Text = hasDb ? number.ToString() : "1",
                AccessibleName = UiLanguage.T("Номер DB", "DB number"), ToolTipText = UiLanguage.T("Номер DB от 1 до 65535", "DB number from 1 to 65535") };
            var apply = new ToolStripMenuItem(UiLanguage.T("Выбрать DB", "Select DB"));
            void SetDb()
            {
                if (!ushort.TryParse(input.Text.Trim(), out var selectedDb) || selectedDb == 0)
                {
                    input.BackColor = Color.MistyRose;
                    input.Focus();
                    return;
                }
                cell.Value = $"DB{selectedDb}";
                menu.Close();
            }
            apply.Click += (_, _) => SetDb();
            input.TextChanged += (_, _) => input.BackColor = SystemColors.Window;
            input.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                SetDb();
            };
            db.DropDownItems.AddRange(new ToolStripItem[] { input, apply });
            menu.Items.Add(db);
            AddChoice("I", UiLanguage.T("I · Входы", "I · Inputs"));
            AddChoice("Q", UiLanguage.T("Q · Выходы", "Q · Outputs"));
            AddChoice("M", UiLanguage.T("M · Меркеры", "M · Memory"));
        }
        else if (SelectedProtocol == DlmsDriver.Protocol)
        {
            AddChoice("1/2", UiLanguage.T("1/2 · Данные", "1/2 · Data"));
            AddChoice("3/2", UiLanguage.T("3/2 · Регистр", "3/2 · Register"));
            AddChoice("4/2", UiLanguage.T("4/2 · Расширенный регистр", "4/2 · Extended register"));
        }
        else
        {
            var areas = SelectedProtocol == "FINS/UDP" ? Enum.GetNames(typeof(FinsArea)) : Enum.GetNames(typeof(McArea));
            foreach (var area in areas) AddChoice(area, area);
        }
        menu.Show(tags, below);
        return menu;
    }
}
