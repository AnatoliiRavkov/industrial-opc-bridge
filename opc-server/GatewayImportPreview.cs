using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private bool PreviewImport(TagConfiguration[] incoming, IReadOnlyList<string> issues)
    {
        using var dialog = new Form
        {
            Text = UiLanguage.T("Предпросмотр импорта", "Import preview"), StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(635, 350), MinimizeBox = false, ShowInTaskbar = false, Font = Font,
        };
        var summary = new Label
        {
            Dock = DockStyle.Top, Height = 44, Padding = new Padding(8),
            Text = issues.Count == 0
                ? UiLanguage.T($"Тегов в файле: {incoming.Length}. Показано до 200.", $"{incoming.Length} tags in the file. Showing up to 200.")
                : UiLanguage.T($"Проблемных строк: {issues.Count}. Исправь файл и повтори импорт.", $"{issues.Count} rows have errors. Fix the file and import it again."),
        };
        var preview = new TextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font(FontFamily.GenericMonospace, Font.Size),
            Lines = issues.Count != 0 ? issues.ToArray() : incoming.Take(200)
                .Select(tag => $"{tag.Name}    {TagAddress.Format(SelectedProtocol, tag)}    {tag.DataType}").ToArray(),
        };
        var proceed = new Button
        {
            Text = UiLanguage.T("Продолжить", "Continue"), AutoSize = true,
            Enabled = issues.Count == 0 && incoming.Length > 0, DialogResult = DialogResult.OK,
        };
        var cancel = new Button { Text = UiLanguage.T("Закрыть", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.AddRange(new Control[] { cancel, proceed });
        dialog.Controls.AddRange(new Control[] { preview, summary, footer });
        dialog.AcceptButton = proceed.Enabled ? proceed : cancel;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK;
    }
}
