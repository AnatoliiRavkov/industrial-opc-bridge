using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Opc.Ua;

namespace ModbusOpcServer;

internal sealed class DeviceSetupForm : Form
{
    private readonly DeviceConfiguration device;
    private readonly bool siemens;
    private readonly TextBox name = new() { Text = "TestTag", Width = 370 };
    private readonly TextBox symbol = new() { Width = 370 };
    private readonly NumericUpDown addressStep = new() { Maximum = ushort.MaxValue, Width = 80 };
    private readonly NumericUpDown count = new() { Minimum = 1, Maximum = 65536, Value = 1, Width = 80 };
    private readonly NumericUpDown stringLength = new() { Minimum = 1, Maximum = 246, Value = 16, Width = 76 };
    private readonly CheckedListBox preview = new() { Width = 550, Height = 175 };
    private readonly NumericUpDown address = new() { Maximum = ushort.MaxValue, Width = 125 };
    private readonly ComboBox function = new() { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox dataType = new() { Width = 125, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox nodes = new() { Width = 370, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button browse = new() { AutoSize = true, Text = UiLanguage.T("Найти теги", "Browse tags") };
    private readonly Button read = new() { AutoSize = true, Text = UiLanguage.T("Прочитать", "Read tag") };
    private readonly Button add = new() { AutoSize = true, Text = UiLanguage.T("Добавить с тегом", "Add with tag"), Enabled = false };
    private readonly Label result = new() { AutoSize = true, MaximumSize = new Size(550, 0) };
    private bool busy;

    private bool tested;
    internal TagConfiguration[] SelectedTags { get; private set; }

    internal DeviceSetupForm(DeviceConfiguration configuration, string targetTable = null)
    {
        device = configuration;
        siemens = device.Mode == SiemensUaDriver.Protocol;
        Text = UiLanguage.T("Проверка нового устройства", "Test new device");
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ClientSize = new Size(610, siemens ? 330 : 520);
        var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(16) };
        var connection = Drivers.IsSerialModbus(device.Mode)
            ? $"{device.Endpoint} · Modbus {device.Mode} · {device.Baud} baud · Unit ID {device.Unit}"
            : device.Endpoint;
        body.Controls.Add(new Label { AutoSize = true, Text = $"{device.Name} · {connection}" });
        if (targetTable != null)
            body.Controls.Add(new Label { AutoSize = true, Text = UiLanguage.T("Таблица: ", "Table: ") +
                (targetTable.Length == 0 ? UiLanguage.T("Основная", "Default") : targetTable) });
        body.Controls.Add(new Label { AutoSize = true, Text = siemens
            ? UiLanguage.T("Выберите тег или введите Node ID, например ns=2;s=Temperature.",
                "Select a tag or enter a Node ID, for example ns=2;s=Temperature.")
            : UiLanguage.T("Выберите область Modbus и укажите адрес с нуля.",
                "Choose a Modbus area and enter a zero-based address.") });
        var availableTypes = Enum.GetValues(typeof(TagDataType)).Cast<TagDataType>()
            .Where(type => type != TagDataType.Auto && (siemens || type is not (TagDataType.Boolean or TagDataType.UInt8)));
        dataType.Items.AddRange(availableTypes.Cast<object>().ToArray());
        dataType.SelectedItem = siemens ? TagDataType.Float64 : TagDataType.UInt16;
        if (siemens)
        {
            var batch = new Button { AutoSize = true, Text = UiLanguage.T("Выбрать несколько тегов…", "Select multiple tags…") };
            body.Controls.Add(batch);
            batch.Click += (_, _) =>
            {
                using var picker = new OpcUaTagImportForm(device, Array.Empty<TagConfiguration>(), null) { Font = Font };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                SelectedTags = picker.SelectedTags;
                DialogResult = DialogResult.OK;
            };
            body.Controls.Add(Row(browse, nodes));
            body.Controls.Add(Row(new Label { Text = "Node ID", AutoSize = true }, symbol));

        }
        else
        {
            function.Items.AddRange(new object[] { "01  Coils", "02  Discrete Inputs", "03  Holding Registers", "04  Input Registers" });
            function.SelectedIndex = 2;
            body.Controls.Add(Row(new Label { Text = UiLanguage.T("Область", "Area"), AutoSize = true }, function));
            body.Controls.Add(Row(new Label { Text = UiLanguage.T("Адрес", "Address"), AutoSize = true }, address,
                new Label { Text = UiLanguage.T("Количество", "Count"), AutoSize = true }, count,
                new Label { Text = UiLanguage.T("Шаг (0 = авто)", "Step (0 = auto)"), AutoSize = true }, addressStep));
            add.Text = UiLanguage.T("Добавить с тегами", "Add with tags");
        }
        var typeRow = Row(new Label { Text = UiLanguage.T("Тип", "Type"), AutoSize = true }, dataType);
        var lengthLabel = new Label { Text = UiLanguage.T("Длина строки, байт", "String bytes"), AutoSize = true };
        if (!siemens) typeRow.Controls.AddRange(new Control[] { lengthLabel, stringLength });
        body.Controls.Add(typeRow);
        body.Controls.Add(Row(new Label { Text = siemens ? UiLanguage.T("Имя тега", "Tag name")
            : UiLanguage.T("Имя или префикс", "Name or prefix"), AutoSize = true }, name));
        if (!siemens)
        {
            body.Controls.Add(preview);
            body.Controls.Add(new Label { AutoSize = true, Text = UiLanguage.T(
                "Проверка чтения необязательна. Будут добавлены отмеченные теги.",
                "Reading is optional. The checked tags will be added.") });
        }
        body.Controls.Add(read);
        body.Controls.Add(result);

        var back = new Button { Text = UiLanguage.T("Назад", "Back"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var skip = new Button { Text = UiLanguage.T("Только устройство", "Device only"), AutoSize = true };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(10, 9, 10, 0), WrapContents = false };
        footer.Controls.AddRange(new Control[] { add, skip, back });
        skip.Visible = targetTable == null;
        Controls.Add(body);
        Controls.Add(footer);
        CancelButton = back;
        AcceptButton = read;

        FormClosing += (_, args) => args.Cancel = busy;
        add.Click += (_, _) =>
        {
            var tags = siemens ? SelectedTags : preview.CheckedItems.Cast<PreviewRow>().Select(row => row.Tag).ToArray();
            if (tags.Length == 0)
            {
                result.Text = UiLanguage.T("Отметьте хотя бы один тег.", "Check at least one tag.");
                return;
            }
            if (targetTable != null)
            {
                var conflict = preview.CheckedItems.Cast<PreviewRow>().FirstOrDefault(row => row.Conflict != null);
                if (conflict != null)
                {
                    result.ForeColor = Color.Firebrick;
                    result.Text = UiLanguage.T($"Снимите отметку с конфликтующего тега {conflict.Tag.Name}. {conflict.Conflict}",
                        $"Uncheck the conflicting tag {conflict.Tag.Name}. {conflict.Conflict}");
                    return;
                }
                foreach (var tag in tags) tag.Table = targetTable;
            }
            SelectedTags = tags;
            DialogResult = DialogResult.OK;
        };
        skip.Click += (_, _) => { SelectedTags = Array.Empty<TagConfiguration>(); DialogResult = DialogResult.OK; };
        browse.Click += async (_, _) => await Run(async () =>
        {
            using var driver = new SiemensUaDriver(device);
            driver.SetTimeout(device.TimeoutMs);
            var found = await driver.Browse();
            nodes.DataSource = found.OrderBy(item => item.Name).ToArray();
            result.Text = UiLanguage.T($"Найдено тегов: {found.Length}", $"Tags found: {found.Length}");
        });
        nodes.DisplayMember = nameof(TagConfiguration.Name);
        nodes.SelectedIndexChanged += (_, _) =>
        {
            if (nodes.SelectedItem is TagConfiguration selected)
            {
                symbol.Text = selected.Symbol;
                dataType.SelectedItem = selected.DataType;
                name.Text = new string((selected.Name ?? "").Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
                if (name.Text.Length == 0) name.Text = "TestTag";
            }
        };
        name.TextChanged += (_, _) => RefreshPreview();
        symbol.TextChanged += (_, _) => ResetResult();
        address.ValueChanged += (_, _) => RefreshPreview();
        count.ValueChanged += (_, _) => RefreshPreview();
        addressStep.ValueChanged += (_, _) => RefreshPreview();
        stringLength.ValueChanged += (_, _) => RefreshPreview();
        dataType.SelectedIndexChanged += (_, _) => RefreshPreview();
        function.SelectedIndexChanged += (_, _) =>
        {
            var bitArea = function.SelectedIndex < 2;
            if (bitArea != (dataType.SelectedItem is TagDataType.Boolean))
            {
                dataType.Items.Clear();
                if (bitArea) dataType.Items.Add(TagDataType.Boolean);
                else dataType.Items.AddRange(availableTypes.Cast<object>().ToArray());
                dataType.SelectedItem = bitArea ? TagDataType.Boolean : TagDataType.UInt16;
            }
            RefreshPreview();
        };
        var refreshing = false;
        preview.ItemCheck += (_, args) =>
        {
            if (refreshing) return;
            var row = (PreviewRow)preview.Items[args.Index];
            if (row.Conflict != null && args.NewValue == CheckState.Checked)
            {
                args.NewValue = CheckState.Unchecked;
                result.ForeColor = Color.Firebrick;
                result.Text = $"{row.Tag.Name} · {row.Conflict}";
            }
            var checkedCount = preview.CheckedIndices.Count
                - (args.CurrentValue == CheckState.Checked ? 1 : 0)
                + (args.NewValue == CheckState.Checked ? 1 : 0);
            add.Enabled = !busy && checkedCount > 0;
        };
        RefreshPreview();

        void RefreshPreview()
        {
            ResetResult();
            if (siemens || dataType.SelectedItem == null) return;
            var type = (TagDataType)dataType.SelectedItem;
            lengthLabel.Visible = stringLength.Visible = type == TagDataType.String;
            refreshing = true;
            preview.BeginUpdate();
            try
            {
                preview.Items.Clear();
                var code = (byte)(function.SelectedIndex + 1);
                var tags = GenerateModbusTags(name.Text.Trim(), (int)address.Value, (int)count.Value, type,
                    (int)stringLength.Value, code, (int)addressStep.Value);
                var words = ModbusAddressStep(code, type, (int)stringLength.Value);
                var conflicts = targetTable == null ? new string[tags.Length] : FindModbusBatchConflicts(device, tags);
                for (var index = 0; index < tags.Length; index++)
                    preview.Items.Add(new PreviewRow(tags[index], words, conflicts[index]), conflicts[index] == null);
                var skipped = conflicts.Count(conflict => conflict != null);
                if (skipped > 0)
                {
                    result.ForeColor = Color.Firebrick;
                    result.Text = UiLanguage.T($"Конфликтующих строк: {skipped}. Они сняты с выбора.",
                        $"Conflicting rows: {skipped}. They are unchecked.");
                }
                preview.SelectedIndex = 0;
            }
            catch (FormatException error)
            {
                result.ForeColor = Color.Firebrick;
                result.Text = error.Message;
            }
            finally
            {
                read.Enabled = preview.Items.Count != 0;
                preview.EndUpdate();
                refreshing = false;
                RefreshAdd();
            }
        }
        read.Click += async (_, _) => await Run(async () =>
        {
            var tag = siemens ? CreateTag() : (preview.SelectedItem as PreviewRow)?.Tag ?? ((PreviewRow)preview.Items[0]).Tag;
            var report = await Task.Run(() => ReadSample(device, tag));
            result.Text = report;
            if (siemens) SelectedTags = new[] { tag };
            tested = true;
        });

        void RefreshAdd() => add.Enabled = !busy && (siemens ? tested : preview.CheckedIndices.Count > 0);

        async Task Run(Func<Task> operation)
        {
            ResetResult();
            busy = true;
            body.Enabled = footer.Enabled = false;
            result.ForeColor = SystemColors.ControlText;
            result.Text = UiLanguage.T("Подождите…", "Working…");
            try { await operation(); }
            catch (Exception error)
            {
                result.ForeColor = Color.Firebrick;
                result.Text = error.GetBaseException().Message;
            }
            finally
            {
                busy = false;
                body.Enabled = footer.Enabled = true;
                RefreshAdd();
            }
        }
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.AddRange(controls);
        return row;
    }

    private void ResetResult()
    {
        tested = false;
        SelectedTags = null;
        add.Enabled = false;
        result.Text = "";
    }

    private sealed class PreviewRow
    {
        internal TagConfiguration Tag { get; }
        private readonly int words;
        internal string Conflict { get; }

        internal PreviewRow(TagConfiguration tag, int registerCount, string conflict)
        {
            Tag = tag;
            words = registerCount;
            Conflict = conflict;
        }

        public override string ToString()
        {
            var range = words == 1 ? Tag.Address.ToString() : $"{Tag.Address}–{Tag.Address + words - 1}";
            var label = $"{Tag.Name} · {range} · {Tag.DataType}";
            return Conflict == null ? label : label + " · " + Conflict;
        }
    }

    internal static string[] FindModbusBatchConflicts(DeviceConfiguration device, TagConfiguration[] proposed)
    {
        var conflicts = new string[proposed.Length];
        if (proposed.Length == 0) return conflicts;
        var function = proposed[0].Function;
        var names = new System.Collections.Generic.HashSet<string>(device.Tags.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
        var occupied = new TagConfiguration[65536];
        foreach (var existing in device.Tags.Where(tag => tag.Function == function))
        {
            var width = ModbusAddressStep(function, TagCodec.Resolve(device, existing), existing.StringLength);
            var end = Math.Min(occupied.Length, existing.Address + width);
            for (var address = (int)existing.Address; address < end; address++)
                occupied[address] ??= existing;
        }
        for (var index = 0; index < proposed.Length; index++)
        {
            var tag = proposed[index];
            var width = ModbusAddressStep(function, TagCodec.Resolve(device, tag), tag.StringLength);
            if (names.Contains(tag.Name))
            {
                conflicts[index] = UiLanguage.T("Имя уже используется", "Name already in use");
                continue;
            }
            for (var address = (int)tag.Address; address < tag.Address + width; address++)
            {
                if (occupied[address] is not TagConfiguration existing) continue;
                conflicts[index] = UiLanguage.T($"Пересечение с {existing.Name}", $"Overlaps {existing.Name}");
                break;
            }
        }
        return conflicts;
    }

    private static int ModbusAddressStep(byte function, TagDataType type, int stringBytes) =>
        function <= 2 ? 1 : TagCodec.WireBytes(type, stringBytes, false) / 2;

    internal static TagConfiguration[] GenerateModbusTags(string prefix, int start, int count, TagDataType type, int stringBytes,
        byte function = 3, int addressStep = 0)
    {
        if (start < 0 || count < 1 || count > 65536)
            throw new FormatException(UiLanguage.T("Проверьте начальный адрес и количество.", "Check the starting address and count."));
        var example = new TagConfiguration { Name = prefix, Function = function, DataType = type, StringLength = stringBytes };
        TagCsv.Validate(example, false, new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase), mode: "TCP");
        var words = ModbusAddressStep(function, type, stringBytes);
        var step = addressStep == 0 ? words : addressStep;
        if (count > 1 && step < words)
            throw new FormatException(UiLanguage.T($"Шаг должен быть не меньше {words}: столько адресов занимает один тег.",
                $"Use an address step of at least {words}, the width of one tag."));
        if (start + (count - 1L) * step + words > 65536)
            throw new FormatException(UiLanguage.T("Последний тег выходит за пределы адресов 0–65535.",
                "The last tag extends beyond addresses 0–65535."));
        var tags = new TagConfiguration[count];
        for (var index = 0; index < tags.Length; index++)
        {
            var tag = example.Copy();
            tag.Name = count == 1 ? prefix : prefix + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            tag.Address = (ushort)(start + index * step);
            tags[index] = tag;
        }
        return tags;
    }

    private TagConfiguration CreateTag()
    {
        var node = symbol.Text.Trim();
        var tag = new TagConfiguration
        {
            Name = name.Text.Trim(), Symbol = node, Address = (ushort)address.Value, Function = 3,
            DataType = siemens ? (TagDataType)dataType.SelectedItem : TagDataType.UInt16,
        };
        TagCsv.Validate(tag, false, new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase), mode: device.Mode);
        return tag;
    }

    internal static string ReadSample(DeviceConfiguration configuration, TagConfiguration tag)
    {
        var stage = configuration.Mode == "S7"
            ? UiLanguage.T("Подключение и чтение S7", "S7 connection and read")
            : UiLanguage.T("Подключение и чтение Modbus", "Modbus connection and read");
        try
        {
            using var driver = Drivers.Connect(configuration, new DeviceDiagnostics());
            driver.SetTimeout(configuration.TimeoutMs);
            DataValue? sample = null;
            var value = driver is SiemensUaDriver ua
                ? ua.ReadTag(tag, step => stage = step, data => sample = data)
                : driver.Read(configuration.Unit, tag);
            var sourceTime = sample == null ? DateTime.MinValue : (DateTime)sample.Value.SourceTimestamp;
            var time = sourceTime == DateTime.MinValue ? DateTime.UtcNow : sourceTime;
            var label = sourceTime == DateTime.MinValue ? UiLanguage.T("Время чтения", "Read time") : UiLanguage.T("Время источника", "Source time");
            return $"{tag.Name} = {TagCodec.Display(value)}\n{sample?.StatusCode.ToString() ?? "Good"} · {label}: {time.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}";
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"{stage}\n{error.GetBaseException().Message}");
        }
    }
}