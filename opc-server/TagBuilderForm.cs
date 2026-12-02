using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class TagBuilderForm : Form
{
    internal TagConfiguration TagResult { get; private set; }

    internal TagBuilderForm(string protocol, string defaultName, string table, HashSet<string> names)
    {
        var s7 = protocol == "S7";
        var fins = protocol == "FINS/UDP";
        var mc = protocol == McDriver.Protocol;
        var mbus = protocol == MbusDriver.Protocol;
        var iec = protocol == Iec104Driver.Protocol;
        var device = new DeviceConfiguration { Mode = protocol };
        Text = UiLanguage.T("Конструктор тега", "Tag builder");
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(540, 338);
        AutoScaleMode = AutoScaleMode.Font;
        BackColor = Color.White;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        var name = new TextBox { Text = defaultName };
        var area = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        var areas = s7 ? new[] { "DB", "I", "Q", "M" } : fins ? Enum.GetNames(typeof(FinsArea))
            : mc ? Enum.GetNames(typeof(McArea)) : mbus || iec ? new[] { protocol } : new[] { "MW", "IW", "M", "I" };
        area.Items.AddRange(areas);
        area.FormattingEnabled = true;
        if (Drivers.IsModbus(protocol))
            area.Format += (_, e) => e.Value = (string)e.ListItem switch
            {
                "MW" => "%MW  ·  Holding Registers (03)", "IW" => "%IW  ·  Input Registers (04)",
                "M" => "%M  ·  Coils (01)", _ => "%I  ·  Discrete Inputs (02)",
            };
        area.SelectedIndex = 0;
        var db = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 1 };
        var type = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        type.Items.AddRange(Enum.GetValues(typeof(TagDataType)).Cast<TagDataType>()
            .Where(value => iec ? value is TagDataType.Auto or TagDataType.Float64 or TagDataType.Boolean
                : mbus ? value is TagDataType.Auto or TagDataType.Float64 : s7 || value != TagDataType.UInt8).Cast<object>().ToArray());
        type.SelectedItem = TagDataType.Auto;
        var address = new TextBox { Text = "0" };
        var length = new NumericUpDown { Minimum = 1, Maximum = 246, Value = 16 };
        var write = new CheckBox { Text = UiLanguage.T("Разрешить запись через OPC UA", "Allow OPC UA writes"), AutoSize = true };
        var preview = new Label { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(34, 99, 182),
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
        var hint = new Label { Dock = DockStyle.Fill, ForeColor = Color.DimGray, Padding = new Padding(12, 0, 0, 0) };
        hint.Text = iec ? UiLanguage.T("IOA — номер сигнала. Его можно найти кнопкой «Найти сигналы».",
            "IOA is the signal number. Use Find signals to look it up.")
            : mbus ? UiLanguage.T("Номер записи в телеграмме с нуля. Публикуется число без масштаба VIF.",
            "Zero-based telegram record number. Values are published without VIF scaling.")
            : s7 ? UiLanguage.T("Примеры: DB1.DBX1.1, DB2.DBD4, Q10.7", "Examples: DB1.DBX1.1, DB2.DBD4, Q10.7")
            : fins ? UiLanguage.T("Номер слова или слово.бит, например 100.03", "Word or word.bit, for example 100.03")
            : mc ? UiLanguage.T("Адрес X/Y/B/W в hex, например 0x1C0", "X/Y/B/W addresses use hex, for example 0x1C0")
            : UiLanguage.T("Адреса с нуля, например %MW100, %IW20, %M10, %I5", "Zero-based addresses, for example %MW100, %IW20, %M10, %I5");
        var fields = new TableLayoutPanel { Dock = DockStyle.Top, Height = 222, ColumnCount = 2, RowCount = 7, Padding = new Padding(14, 8, 14, 0) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 153));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Field(int row, string title, Control field)
        {
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            fields.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            field.Dock = DockStyle.Fill;
            fields.Controls.Add(field, 1, row);
        }
        Field(0, UiLanguage.T("Имя тега", "Tag name"), name);
        Field(1, UiLanguage.T("Область", "Area"), area);
        Field(2, UiLanguage.T("Номер DB", "DB number"), db);
        Field(3, UiLanguage.T("Адрес / смещение", "Address / offset"), address);
        Field(4, UiLanguage.T("Тип данных", "Data type"), type);
        Field(5, UiLanguage.T("Длина строки, байт", "String length, bytes"), length);
        Field(6, "", write);
        if (!s7)
        {
            fields.RowStyles[2].Height = 0;
            db.Visible = fields.GetControlFromPosition(0, 2).Visible = false;
            fields.Height -= 30;
        }
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6, 0, 6, 0) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(preview, 0, 0);
        panel.Controls.Add(hint, 0, 1);
        var ok = new Button { Text = UiLanguage.T("Добавить", "Add"), Width = 90 };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), Width = 90, DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 47, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(12, 8, 12, 0), BackColor = Color.FromArgb(240, 244, 249) };
        footer.Controls.AddRange(new Control[] { cancel, ok });
        Controls.AddRange(new Control[] { panel, footer, fields });
        AcceptButton = ok;
        CancelButton = cancel;
        Shown += (_, _) => { name.Focus(); name.SelectAll(); };

        TagConfiguration Read()
        {
            var tag = new TagConfiguration { Name = name.Text.Trim(), Table = table,
                DataType = (TagDataType)type.SelectedItem, StringLength = (int)length.Value };
            if (!TagAddress.Apply(protocol, (string)area.SelectedItem, (ushort)db.Value, address.Text, tag))
                throw new FormatException(UiLanguage.T("Проверь адрес и размер выбранного типа.", "Check the address and the selected data type size."));
            tag.Writable = write.Checked && Drivers.CanWrite(device, tag);
            return tag;
        }
        void UpdatePreview()
        {
            db.Enabled = (string)area.SelectedItem == "DB";
            length.Enabled = (TagDataType)type.SelectedItem == TagDataType.String;
            try
            {
                var tag = Read();
                write.Enabled = Drivers.CanWrite(device, tag);
                preview.Text = $"{TagAddress.Format(protocol, tag)}  ·  {TagCodec.Resolve(device, tag)}";
            }
            catch (FormatException error) { preview.Text = error.Message; }
        }
        address.TextChanged += (_, _) => UpdatePreview();
        area.SelectedIndexChanged += (_, _) => UpdatePreview();
        type.SelectedIndexChanged += (_, _) => UpdatePreview();
        db.ValueChanged += (_, _) => UpdatePreview();
        length.ValueChanged += (_, _) => UpdatePreview();
        ok.Click += (_, _) =>
        {
            try
            {
                var tag = Read();
                TagCsv.Validate(tag, s7, names, fins, mc, mbus, iec);
                TagResult = tag;
                DialogResult = DialogResult.OK;
            }
            catch (FormatException error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        UpdatePreview();
    }
}
