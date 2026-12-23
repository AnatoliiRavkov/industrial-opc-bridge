using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class S7BatchForm : Form
{
    private readonly CheckedListBox preview = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(8) };
    private readonly Button add = new() { AutoSize = true, Text = UiLanguage.T("Добавить отмеченные", "Add checked") };
    private readonly Button read = new() { AutoSize = true, Text = UiLanguage.T("Прочитать строку", "Read row") };
    private bool busy, loading;

    internal TagConfiguration[] SelectedTags { get; private set; }

    internal S7BatchForm(DeviceConfiguration device, string table)
    {
        Text = UiLanguage.T("Группа тегов Siemens S7", "Siemens S7 tag batch");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(710, 460);
        MinimumSize = new Size(710, 405);
        ShowInTaskbar = false;
        var area = Choices(Enum.GetValues(typeof(S7Area)), S7Area.DB);
        var type = Choices(Enum.GetValues(typeof(TagDataType)).Cast<TagDataType>()
            .Where(value => value is not (TagDataType.Auto or TagDataType.String)).ToArray(), TagDataType.Boolean);
        var db = Number(1, 65535, 1);
        var offset = Number(0, 65535);
        var bit = Number(0, 7);
        var count = Number(1, 65536, 1);
        var step = Number(0, 524287);
        var prefix = new TextBox { Width = 150, Text = "Tag" };
        var stepLabel = new Label { AutoSize = true };
        var dbLabel = LabelFor("DB");
        var bitLabel = LabelFor(UiLanguage.T("Бит", "Bit"));
        var heading = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 150, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(6) };
        heading.Controls.Add(LabelFor($"{device.Name} · {device.Endpoint} · {UiLanguage.T("Таблица", "Table")}: " +
            (string.IsNullOrEmpty(table) ? UiLanguage.T("Основная", "Default") : table)));
        var addresses = Row(LabelFor(UiLanguage.T("Область", "Area")), area, dbLabel, db,
            LabelFor(UiLanguage.T("Байт", "Byte")), offset, bitLabel, bit, LabelFor(UiLanguage.T("Тип", "Type")), type);
        var settings = Row(LabelFor(UiLanguage.T("Префикс", "Prefix")), prefix,
            LabelFor(UiLanguage.T("Количество", "Count")), count, stepLabel, step);
        heading.Controls.Add(addresses);
        heading.Controls.Add(settings);
        var import = new Button { AutoSize = true, Text = UiLanguage.T("Импорт DB из файлов TIA XML…", "Import DBs from TIA XML…") };
        var reset = new Button { AutoSize = true, Text = UiLanguage.T("Вернуться к генератору", "Back to generator"), Visible = false };
        var skippedDetails = new Button { AutoSize = true, Text = UiLanguage.T("Почему пропущено…", "Why fields were skipped…"), Visible = false };
        string[] missingFields = Array.Empty<string>();
        heading.Controls.Add(Row(import, reset, skippedDetails));
        skippedDetails.Click += (_, _) =>
        {
            using var details = new Form { Text = skippedDetails.Text, ClientSize = new Size(690, 360), StartPosition = FormStartPosition.CenterParent };
            details.Controls.Add(new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
                ScrollBars = ScrollBars.Vertical, Lines = missingFields });
            details.ShowDialog(this);
        };

        var check = new Button { AutoSize = true, Text = UiLanguage.T("Проверить отмеченные", "Check selected") };
        var stop = new Button { AutoSize = true, Text = UiLanguage.T("Остановить проверку", "Stop checking"), Visible = false };
        CancellationTokenSource checking = null;
        var close = new Button { AutoSize = true, Text = UiLanguage.T("Назад", "Back"), DialogResult = DialogResult.Cancel };
        var onlyDevice = new Button { AutoSize = true, Text = UiLanguage.T("Только устройство", "Device only"), Visible = table == null };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
        footer.Controls.AddRange(new Control[] { add, check, read, stop, onlyDevice, close });
        Controls.AddRange(new Control[] { preview, status, footer, heading });
        CancelButton = close;
        FormClosing += (_, args) => args.Cancel = busy;
        onlyDevice.Click += (_, _) => { SelectedTags = Array.Empty<TagConfiguration>(); DialogResult = DialogResult.OK; };
        add.Click += (_, _) =>
        {
            var selected = preview.CheckedItems.Cast<BatchRow>().Select(row => row.Tag).ToArray();
            if (selected.Length == 0) return;
            SelectedTags = selected;
            DialogResult = DialogResult.OK;
        };
        preview.ItemCheck += (_, args) =>
        {
            if (loading) return;
            if (((BatchRow)preview.Items[args.Index]).Conflict != null) args.NewValue = CheckState.Unchecked;
            add.Enabled = check.Enabled = !busy && preview.CheckedIndices.Count - (args.CurrentValue == CheckState.Checked ? 1 : 0)
                + (args.NewValue == CheckState.Checked ? 1 : 0) > 0;
        };
        read.Click += async (_, _) =>
        {
            if (preview.SelectedItem is not BatchRow row) return;
            busy = true;
            heading.Enabled = preview.Enabled = footer.Enabled = false;
            SetStatus(UiLanguage.T("Подождите…", "Working…"));
            try { SetStatus(await Task.Run(() => DeviceSetupForm.ReadSample(device, row.Tag))); }
            catch (Exception error) { SetStatus(error.GetBaseException().Message, true); }
            finally
            {
                busy = false;
                heading.Enabled = preview.Enabled = footer.Enabled = true;
            }
        };

        stop.Click += (_, _) =>
        {
            checking?.Cancel();
            stop.Enabled = false;
        };
        check.Click += async (_, _) =>
        {
            var indices = preview.CheckedIndices.Cast<int>().ToArray();
            if (indices.Length == 0 || busy) return;
            var tags = indices.Select(index => ((BatchRow)preview.Items[index]).Tag).ToArray();
            using var cancellation = new CancellationTokenSource();
            checking = cancellation;
            busy = true;
            heading.Enabled = preview.Enabled = add.Enabled = check.Enabled = read.Enabled = onlyDevice.Enabled = close.Enabled = false;
            stop.Visible = stop.Enabled = true;
            SetStatus(UiLanguage.T($"Проверка тегов: {tags.Length}…", $"Checking {tags.Length} tags…"));
            try
            {
                var token = cancellation.Token;
                var outcomes = await Task.Run(() =>
                {
                    using var driver = Drivers.Connect(device, new DeviceDiagnostics());
                    driver.SetTimeout(device.TimeoutMs);
                    return CheckTags(tags, tag => driver.Read(device.Unit, tag), token);
                });
                var selectedIndex = preview.SelectedIndex;
                preview.BeginUpdate();
                loading = true;
                try
                {
                    for (var i = 0; i < indices.Length; i++)
                    {
                        var index = indices[i];
                        var row = (BatchRow)preview.Items[index];
                        preview.Items[index] = new BatchRow(row.Tag, row.Conflict, outcomes[i].text ??
                            UiLanguage.T("Не проверен", "Not checked"));
                        preview.SetItemChecked(index, true);
                    }
                    preview.SelectedIndex = selectedIndex;
                }
                finally
                {
                    loading = false;
                    preview.EndUpdate();
                }
                var good = outcomes.Count(outcome => outcome.ok);
                var failed = outcomes.Count(outcome => outcome.text != null && !outcome.ok);
                var pending = tags.Length - good - failed;
                SetStatus(UiLanguage.T($"Успешно: {good} · Ошибок: {failed} · Не проверено: {pending}",
                    $"Read: {good} · Errors: {failed} · Not checked: {pending}"), failed != 0);
            }
            catch (Exception error) { SetStatus(error.GetBaseException().Message, true); }
            finally
            {
                checking = null;
                busy = false;
                stop.Visible = false;
                heading.Enabled = preview.Enabled = onlyDevice.Enabled = close.Enabled = true;
                read.Enabled = preview.Items.Count > 0;
                add.Enabled = check.Enabled = preview.CheckedIndices.Count > 0;
            }
        };

        import.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "TIA Portal XML (*.xml)|*.xml", Multiselect = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var files = dialog.FileNames;
                busy = true;
                heading.Enabled = preview.Enabled = footer.Enabled = false;
                SetStatus(UiLanguage.T("Чтение XML-файлов…", "Reading XML files…"));
                var imported = await Task.Run(() => TiaDbImport.ImportFiles(files, table ?? ""));
                if (imported.tags.Length != 0)
                {
                    var existing = table == null ? new DeviceConfiguration { Mode = "S7", Tags = Array.Empty<TagConfiguration>() } : device;
                    var rows = FindConflicts(existing, imported.tags, true).ToArray();
                    Populate(rows);
                    addresses.Enabled = settings.Enabled = false;
                    reset.Visible = true;
                    missingFields = imported.details;
                    skippedDetails.Visible = missingFields.Length > 0;
                    var conflicts = rows.Count(row => row.Conflict != null);
                    var blocks = imported.tags.Select(tag => tag.DataBlock).Distinct().Count();
                    SetStatus(UiLanguage.T($"Блоков: {blocks} · Тегов: {rows.Length} · Пропущено полей: {imported.skipped} · Конфликты: {conflicts}",
                        $"Blocks: {blocks} · Tags: {rows.Length} · Fields skipped: {imported.skipped} · Conflicts: {conflicts}"), conflicts != 0);
                }
                else SetStatus(UiLanguage.T("Не загружено ни одного блока.", "No blocks imported."), true);
                if (imported.errors.Length != 0)
                    MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, imported.errors),
                        UiLanguage.T("Пропущенные XML-файлы", "Skipped XML files"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or XmlException)
            {
                SetStatus(error.Message, true);
            }
            finally
            {
                busy = false;
                heading.Enabled = preview.Enabled = footer.Enabled = true;
            }
        };
        reset.Click += (_, _) =>
        {
            addresses.Enabled = settings.Enabled = true;
            reset.Visible = skippedDetails.Visible = false;
            RefreshPreview();
        };

        area.SelectedIndexChanged += (_, _) => RefreshPreview();
        type.SelectedIndexChanged += (_, _) => RefreshPreview();
        foreach (var number in new[] { db, offset, bit, count, step })
            number.ValueChanged += (_, _) => RefreshPreview();
        prefix.TextChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        void Populate(BatchRow[] rows)
        {
            loading = true;
            preview.BeginUpdate();
            try
            {
                preview.Items.Clear();
                foreach (var row in rows) preview.Items.Add(row, row.Conflict == null);
                preview.SelectedIndex = rows.Length == 0 ? -1 : 0;
            }
            finally
            {
                preview.EndUpdate();
                loading = false;
                read.Enabled = rows.Length > 0;
                add.Enabled = check.Enabled = preview.CheckedIndices.Count > 0;
            }
        }

        void RefreshPreview()
        {
            var memory = (S7Area)area.SelectedItem;
            var dataType = (TagDataType)type.SelectedItem;
            var isBit = dataType == TagDataType.Boolean;
            dbLabel.Visible = db.Visible = memory == S7Area.DB;
            bitLabel.Visible = bit.Visible = isBit;
            stepLabel.Text = isBit ? UiLanguage.T("Шаг, бит (0 = авто)", "Step, bits (0 = auto)")
                : UiLanguage.T("Шаг, байт (0 = авто)", "Step, bytes (0 = auto)");
            SetStatus(UiLanguage.T("Чтение необязательно. Будут добавлены отмеченные теги.",
                "Reading is optional. The checked tags will be added."));
            loading = true;
            preview.BeginUpdate();
            try
            {
                preview.Items.Clear();
                var tags = Generate(device, table ?? "", prefix.Text.Trim(), memory, (ushort)db.Value, (ushort)offset.Value,
                    isBit ? (int)bit.Value : -1, dataType, (int)count.Value, (int)step.Value);
                var rows = table == null ? tags.Select(tag => new BatchRow(tag, null)).ToArray()
                    : FindConflicts(device, tags).ToArray();
                foreach (var row in rows) preview.Items.Add(row, row.Conflict == null);
                preview.SelectedIndex = 0;
                var conflicts = rows.Count(row => row.Conflict != null);
                if (conflicts != 0) SetStatus(UiLanguage.T($"Снято с выбора конфликтующих строк: {conflicts}.",
                    $"Conflicting rows unchecked: {conflicts}."), true);
            }
            catch (FormatException error) { SetStatus(error.Message, true); }
            finally
            {
                preview.EndUpdate();
                loading = false;
                read.Enabled = preview.Items.Count > 0;
                add.Enabled = check.Enabled = preview.CheckedIndices.Count > 0;
            }
        }
    }

    private void SetStatus(string text, bool error = false)
    {
        status.Text = text;
        status.ForeColor = error ? Color.Firebrick : SystemColors.ControlText;
    }

    private static NumericUpDown Number(int min, int max, int value = 0) =>
        new() { Minimum = min, Maximum = max, Value = value, Width = 78 };

    private static ComboBox Choices(Array values, object selected)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 104 };
        combo.Items.AddRange(values.Cast<object>().ToArray());
        combo.SelectedItem = selected;
        return combo;
    }

    private static Label LabelFor(string text) => new() { AutoSize = true, Text = text, Margin = new Padding(3, 6, 3, 0) };

    private static FlowLayoutPanel Row(params Control[] children)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.AddRange(children);
        return row;
    }

    internal static TagConfiguration[] Generate(DeviceConfiguration device, string table, string prefix, S7Area area,
        ushort db, ushort offset, int bit, TagDataType type, int count, int step)
    {
        var initial = new TagConfiguration { Name = prefix, Table = table, S7Area = area, DataBlock = area == S7Area.DB ? db : (ushort)0,
            Address = offset, S7Bit = bit, DataType = type };
        TagCsv.Validate(initial, true, new HashSet<string>(StringComparer.OrdinalIgnoreCase), mode: device.Mode);
        var isBit = bit >= 0;
        var width = isBit ? 1 : TagCodec.WireBytes(type, initial.StringLength, true);
        var stride = step == 0 ? width : step;
        if (count < 1 || count > 65536 || (count > 1 && stride < width))
            throw new FormatException(UiLanguage.T($"Проверьте количество. Шаг должен быть не меньше {width}.",
                $"Check the count. The step must be at least {width}."));
        var first = isBit ? offset * 8 + bit : offset;
        var limit = isBit ? 65536 * 8 : 65536;
        if (first + (count - 1L) * stride + width > limit)
            throw new FormatException(UiLanguage.T("Последний тег выходит за пределы байта 65535.", "The last tag extends past byte 65535."));
        var tags = new TagConfiguration[count];
        for (var index = 0; index < tags.Length; index++)
        {
            var position = first + index * stride;
            var tag = initial.Copy();
            tag.Name = count == 1 ? prefix : prefix + (index + 1).ToString(CultureInfo.InvariantCulture);
            tag.Address = (ushort)(isBit ? position / 8 : position);
            tag.S7Bit = isBit ? position % 8 : -1;
            tags[index] = tag;
        }
        return tags;
    }

    internal sealed class BatchRow
    {
        internal readonly TagConfiguration Tag;
        internal readonly string Conflict;
        private readonly string result;
        internal BatchRow(TagConfiguration tag, string conflict, string result = null)
        {
            Tag = tag;
            Conflict = conflict;
            this.result = result;
        }
        public override string ToString() => $"{Tag.Name} · {TagAddress.Format("S7", Tag)} · {Tag.DataType}" +
            (Conflict == null ? "" : " · " + Conflict) + (result == null ? "" : " · " + result);
    }

    internal static (string text, bool ok)[] CheckTags(TagConfiguration[] tags,
        Func<TagConfiguration, object> read, CancellationToken cancellation)
    {
        var results = new (string text, bool ok)[tags.Length];
        for (var index = 0; index < tags.Length && !cancellation.IsCancellationRequested; index++)
        {
            try { results[index] = (TagCodec.Display(read(tags[index])), true); }
            catch (Exception error) when (Drivers.IsCommunicationError(error) || Drivers.IsDeviceReplyError(error))
            {
                results[index] = (UiLanguage.T("Ошибка: ", "Error: ") + error.GetBaseException().Message.Replace('\r', ' ').Replace('\n', ' '), false);
                if (!Drivers.IsDeviceReplyError(error)) break;
            }
        }
        return results;
    }

    internal static IEnumerable<BatchRow> FindConflicts(DeviceConfiguration device, TagConfiguration[] tags, bool checkIncoming = false)
    {
        var names = new HashSet<string>(device.Tags.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var group in tags.GroupBy(tag => (tag.S7Area, db: tag.S7Area == S7Area.DB ? tag.DataBlock : (ushort)0)))
            foreach (var row in FindGroupConflicts(device, group.Key.S7Area, group.Key.db, group, names, checkIncoming))
                yield return row;
    }

    private static IEnumerable<BatchRow> FindGroupConflicts(DeviceConfiguration device, S7Area area, ushort db,
        IEnumerable<TagConfiguration> tags, HashSet<string> names, bool checkIncoming)
    {
        var existing = device.Tags.Where(tag => tag.S7Area == area && (area != S7Area.DB || tag.DataBlock == db))
            .Select(tag => (tag.Name, range: Range(device, tag))).OrderBy(item => item.range.start).ToArray();
        var index = 0;
        var incomingEnd = 0;
        string incomingName = null;
        foreach (var tag in tags.OrderBy(tag => Range(device, tag).start))
        {
            var range = Range(device, tag);
            while (index < existing.Length && existing[index].range.end <= range.start) index++;
            var conflict = names.Contains(tag.Name) ? UiLanguage.T("Имя уже используется", "Name already in use")
                : index < existing.Length && existing[index].range.start < range.end
                    ? UiLanguage.T($"Пересечение с {existing[index].Name}", $"Overlaps {existing[index].Name}") : null;
            if (checkIncoming && conflict == null)
            {
                if (range.start < incomingEnd)
                    conflict = UiLanguage.T($"Пересечение с {incomingName}", $"Overlaps {incomingName}");
                else
                {
                    names.Add(tag.Name);
                    incomingEnd = range.end;
                    incomingName = tag.Name;
                }
            }
            yield return new BatchRow(tag, conflict);
        }
    }

    private static (int start, int end) Range(DeviceConfiguration device, TagConfiguration tag)
    {
        var start = tag.Address * 8 + Math.Max(0, tag.S7Bit);
        var size = tag.S7Bit >= 0 ? 1 : TagCodec.WireBytes(TagCodec.Resolve(device, tag), tag.StringLength, true) * 8;
        return (start, start + size);
    }
}