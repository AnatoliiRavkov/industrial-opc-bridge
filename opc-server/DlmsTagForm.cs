using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;

namespace ModbusOpcServer;

internal sealed class DlmsTagForm : Form
{
    private sealed class Preset
    {
        internal string Label { get; }
        internal string Obis { get; }
        internal ushort ClassId { get; }
        internal bool TextValue { get; }
        internal Preset(string label, string obis, ushort classId, bool textValue = false)
        { Label = label; Obis = obis; ClassId = classId; TextValue = textValue; }
        public override string ToString() => Label;
    }

    internal TagConfiguration TagResult { get; private set; }

    internal DlmsTagForm(DeviceConfiguration device, string defaultName, string table, HashSet<string> names)
    {
        Text = UiLanguage.T("Показание счётчика DLMS", "DLMS meter reading");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ClientSize = new Size(570, 338);
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        var fields = new TableLayoutPanel { Dock = DockStyle.Top, Height = 204, ColumnCount = 2, RowCount = 6, Padding = new Padding(12) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Field(int row, string label, Control control)
        {
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            fields.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            control.Dock = DockStyle.Fill;
            fields.Controls.Add(control, 1, row);
        }
        var preset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        preset.Items.AddRange(new object[]
        {
            new Preset(UiLanguage.T("Активная энергия, потребление", "Active energy imported"), "1.0.1.8.0.255", 3),
            new Preset(UiLanguage.T("Напряжение L1", "Phase L1 voltage"), "1.0.32.7.0.255", 3),
            new Preset(UiLanguage.T("Ток L1", "Phase L1 current"), "1.0.31.7.0.255", 3),
            new Preset(UiLanguage.T("Серийный номер счётчика", "Meter serial number"), "0.0.96.1.0.255", 1, true),
            new Preset(UiLanguage.T("Другой объект", "Other object"), "", 3),
        });
        var name = new TextBox { Text = defaultName };
        var obis = new TextBox();
        var classId = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 3 };
        var attribute = new NumericUpDown { Minimum = 1, Maximum = 127, Value = 2 };
        var dataType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        dataType.Items.AddRange(new object[] { TagDataType.Float64, TagDataType.String, TagDataType.Boolean });
        Field(0, UiLanguage.T("Показание", "Reading"), preset);
        Field(1, UiLanguage.T("Имя тега", "Tag name"), name);
        Field(2, UiLanguage.T("Код из паспорта (OBIS)", "Meter code (OBIS)"), obis);
        Field(3, UiLanguage.T("Класс объекта", "Object class"), classId);
        Field(4, UiLanguage.T("Номер атрибута", "Attribute number"), attribute);
        Field(5, UiLanguage.T("Тип значения", "Value type"), dataType);
        var help = new Label { Dock = DockStyle.Fill, Padding = new Padding(14, 7, 14, 0), ForeColor = Color.DimGray };
        var test = new Button { Text = UiLanguage.T("Проверить чтение", "Test reading"), AutoSize = true };
        var add = new Button { Text = UiLanguage.T("Добавить", "Add"), AutoSize = true };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 47, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(9, 7, 9, 0) };
        footer.Controls.AddRange(new Control[] { cancel, add, test });
        Controls.AddRange(new Control[] { help, footer, fields });
        AcceptButton = add;
        CancelButton = cancel;
        var testing = false;
        FormClosing += (_, e) => e.Cancel = testing;
        preset.SelectedIndexChanged += (_, _) =>
        {
            var selected = (Preset)preset.SelectedItem;
            obis.Text = selected.Obis;
            classId.Value = selected.ClassId;
            attribute.Value = 2;
            dataType.SelectedItem = selected.TextValue ? TagDataType.String : TagDataType.Float64;
            help.Text = UiLanguage.T("Выбери готовое показание и нажми «Проверить чтение». Если объект недоступен, проверь код в паспорте счётчика.",
                "Choose a preset and select Test reading. If it is unavailable, check the meter's documentation for its code.");
        };
        preset.SelectedIndex = 0;
        TagConfiguration Read()
        {
            if (!DlmsDriver.TryObis(obis.Text, out var code))
                throw new FormatException(UiLanguage.T("Код OBIS должен содержать шесть чисел, например 1.0.1.8.0.255.",
                    "An OBIS code has six numbers, for example 1.0.1.8.0.255."));
            return new TagConfiguration
            {
                Name = name.Text.Trim(), Table = table, DlmsObis = string.Join(".", code), DataBlock = (ushort)classId.Value,
                Function = (byte)attribute.Value, DataType = (TagDataType)dataType.SelectedItem,
            };
        }
        test.Click += async (_, _) =>
        {
            if (testing) return;
            testing = true;
            fields.Enabled = add.Enabled = cancel.Enabled = test.Enabled = false;
            try
            {
                var tag = Read();
                help.Text = UiLanguage.T("Подключение к счётчику…", "Connecting to the meter…");
                var result = await Task.Run(() =>
                {
                    using var driver = new DlmsDriver(device);
                    driver.SetTimeout(device.TimeoutMs);
                    var value = TagCodec.Display(driver.Read(device.Unit, tag));
                    if (device.DlmsScaleValues && tag.Function == 2 && tag.DataBlock is 3 or 4 && tag.DataType == TagDataType.Float64)
                    {
                        var unit = driver.ReadScale(tag.DataBlock, tag.DlmsObis).unit;
                        var symbol = unit switch
                        {
                            27 => "W", 28 => "VA", 29 => "var", 30 => "Wh", 31 => "VAh", 32 => "varh",
                            33 => "A", 35 => "V", 44 => "Hz",
                            _ => UiLanguage.T($"код единицы {unit}", $"unit code {unit}"),
                        };
                        return $"{value} {symbol}";
                    }
                    return value;
                });
                help.Text = UiLanguage.T($"Получено значение: {result}", $"Value received: {result}");
            }
            catch (Exception error) { help.Text = error.GetBaseException().Message; }
            finally { testing = false; fields.Enabled = add.Enabled = cancel.Enabled = test.Enabled = true; }
        };
        add.Click += (_, _) =>
        {
            try
            {
                var tag = Read();
                TagCsv.Validate(tag, false, names, dlms: true);
                TagResult = tag;
                DialogResult = DialogResult.OK;
            }
            catch (FormatException error) { help.Text = error.Message; }
        };
    }
}
