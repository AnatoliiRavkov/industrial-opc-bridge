using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private const string TiaFilter = "TIA Portal (*.xlsx)|*.xlsx";

    private void ImportTiaTags()
    {
        if (SelectedProtocol != "S7" || runtime != null || busy) return;
        using var dialog = new OpenFileDialog { Filter = TiaFilter };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var current = ReadTagGrid();
            var incoming = TiaTagWorkbook.Import(dialog.FileName);
            var names = new HashSet<string>(current.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
            var stagedTables = tableNames.ToList();
            foreach (var tag in incoming)
            {
                if (!names.Add(tag.Name))
                    throw new FormatException(UiLanguage.T($"Тег «{tag.Name}» уже есть у устройства.", $"The device already has a tag named “{tag.Name}”."));
                if (tables.SelectedIndex > 0)
                {
                    tag.Table = ActiveTable;
                    continue;
                }
                if (string.Equals(tag.Table, "Default tag table", StringComparison.OrdinalIgnoreCase))
                    tag.Table = "";
                if (tag.Table.Length == 0) continue;
                if (tag.Table.Length > 60)
                    throw new FormatException(UiLanguage.T($"Имя таблицы «{tag.Table}» превышает 60 символов.", $"Table name “{tag.Table}” exceeds 60 characters."));
                var prior = stagedTables.Find(x => string.Equals(x, tag.Table, StringComparison.OrdinalIgnoreCase));
                if (prior == null) stagedTables.Add(tag.Table);
                else tag.Table = prior;
            }
            var selection = tables.SelectedIndex;
            if (!PreviewImport(incoming, Array.Empty<string>())) return;
            tableNames.Clear();
            tableNames.AddRange(stagedTables);
            ShowTags(current.Concat(incoming));
            RefreshTables(selection);
            status.Text = UiLanguage.T($"Импортировано тегов TIA: {incoming.Length}.", $"TIA tags imported: {incoming.Length}.");
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
            error is FormatException || error is InvalidOperationException || error is XmlException || error is ArgumentException)
        {
            MessageBox.Show(this, error.Message, UiLanguage.T("Ошибка импорта TIA", "TIA import failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportTiaTags()
    {
        if (SelectedProtocol != "S7" || busy) return;
        try
        {
            var current = runtime == null ? ReadTagGrid() : devices[selected].Tags;
            if (tables.SelectedIndex > 0)
                current = current.Where(tag => string.Equals(tag.Table, ActiveTable, StringComparison.OrdinalIgnoreCase)).ToArray();
            var exported = current.Where(TiaTagWorkbook.CanExport).ToArray();
            if (exported.Length == 0)
                throw new FormatException(UiLanguage.T("В выбранной таблице нет тегов I, Q и M для экспорта в TIA.",
                    "The selected table has no I, Q or M tags to export to TIA."));
            var skipped = current.Length - exported.Length;
            if (skipped > 0 && MessageBox.Show(this, UiLanguage.T(
                $"В книгу PLC-тегов войдут только I, Q и M. Пропустить остальные теги ({skipped})?",
                $"The PLC tag workbook will include only I, Q and M. Skip the other tags ({skipped})?"),
                "TIA Portal", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            using var dialog = new SaveFileDialog { Filter = TiaFilter, DefaultExt = "xlsx", FileName = "plc-tags.xlsx" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            TiaTagWorkbook.Export(dialog.FileName, exported);
            if (runtime == null) status.Text = UiLanguage.T($"Экспортировано тегов TIA: {exported.Length}.", $"TIA tags exported: {exported.Length}.");
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
            error is FormatException || error is InvalidOperationException || error is ArgumentException)
        {
            MessageBox.Show(this, error.Message, UiLanguage.T("Ошибка экспорта TIA", "TIA export failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
