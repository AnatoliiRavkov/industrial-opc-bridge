using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void EditProcessing(DataGridViewRow row)
    {
        if (runtime != null || busy || row?.DataGridView != tags || row.IsNewRow) return;
        if (!tags.EndEdit() || row.DataGridView != tags) return;
        var config = row.Cells["Processing"].Value as TagConfiguration ?? new TagConfiguration();
        string T(string ru,string en) => UiLanguage.T(ru,en);
        using var dialog = new Form {
            Text = T("Параметры тега","Tag settings") + " — " + row.Cells["Name"].Value,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            Font = Font, ClientSize = new Size(495,405), BackColor = Color.White, AutoScaleMode = AutoScaleMode.Font,
            MinimizeBox=false, MaximizeBox=false, ShowInTaskbar=false, Icon=Icon
        };
        void LabelAt(string text, int y, int height=23, bool hint=false)
        {
            dialog.Controls.Add(new Label { Text=text, Left=16,Top=y, Width=hint?460:210, Height=height,
                ForeColor=hint ? Color.DimGray : Navy,TextAlign=ContentAlignment.MiddleLeft });
        }
        TextBox Field(string title, int top, string value)
        {
            LabelAt(title,top);
            var control = new TextBox { Left=230, Top=top, Width=242, Text=value };
            dialog.Controls.Add(control);
            return control;
        }
        var device = new DeviceConfiguration { Mode=SelectedProtocol, SiemensUaSubscribe=siemensSubscribe.Checked };
        var tag = config.Copy();
        tag.Name=Convert.ToString(row.Cells["Name"].Value);
        tag.Writable=row.Cells["Writable"].Value is true;
        tag.MmsFromReport=row.Cells["MmsFromReport"].Value is true;
        if (Enum.TryParse<TagDataType>(Convert.ToString(row.Cells["Type"].Value),out var type)) tag.DataType=type;
        if (byte.TryParse(Convert.ToString(row.Cells["Function"].Value),out var function)) tag.Function=function;
        if (SelectedProtocol=="S7" && TryS7Area(Convert.ToString(row.Cells["Function"].Value),out _,out var area)) tag.S7Area=area;
        if (SelectedProtocol==McDriver.Protocol && Enum.TryParse<McArea>(Convert.ToString(row.Cells["Function"].Value),out var mc)) tag.McArea=mc;
        var timed=TagProcessing.Timed(device,tag);
        var scan=Field(T("Период опроса, мс","Scan interval, ms"),16,tag.ScanMs.ToString());
        scan.Enabled=timed && string.IsNullOrEmpty(tag.ScanGroup);
        if (!timed) scan.Text="0";
        LabelAt(!string.IsNullOrEmpty(tag.ScanGroup) ? T("Период задаёт группа «","Period set by group “") + tag.ScanGroup + T("».","”.")
            : timed ? T("0 — период устройства. Допустимо от 10 до 3 600 000 мс.","0 uses device timing. Range 10 to 3,600,000 ms.")
            : T("Период задаёт источник данных или подписка.","Timing is controlled by the data source or subscription."),43,27,true);
        var gain=Field(T("Коэффициент","Gain"),80,TagCodec.Display(tag.Gain));
        var offset=Field(T("Смещение","Offset"),112,TagCodec.Display(tag.Offset));
        var unit=Field(T("Единица измерения","Engineering unit"),144,tag.EngineeringUnit);
        unit.MaxLength=32;
        var band=Field(T("Deadband, абс.","Absolute deadband"),176,TagCodec.Display(tag.Deadband));
        LabelAt(T("OPC UA = исходное × коэффициент + смещение. При масштабировании тип OPC UA — Double. Deadband задаётся в выходных единицах, 0 отключает фильтр.",
            "OPC UA = raw × gain + offset. Scaled tags expose Double. Deadband uses output units. Set it to 0 to disable filtering."),204,55,true);
        var verify=new CheckBox { Left=16,Top=268,Width=460,Height=26,Checked=tag.VerifyWrite,
            Text=T("Проверять запись обратным чтением","Verify writes by immediate readback") };
        verify.Enabled=tag.Writable && Drivers.CanWrite(device,tag);
        if (!verify.Enabled) verify.Checked=false;
        dialog.Controls.Add(verify);
        LabelAt(T("Для проверки требуется разрешение записи. Повторная запись не выполняется.",
            "Enable tag writes to verify. The bridge never retries the write."),298,40,true);
        var ok=new Button {Text=T("Применить","Apply"),Left=260,Top=355,Width=103,Height=32};
        var cancel=new Button {Text=T("Отмена","Cancel"),Left=372,Top=355,Width=103,Height=32,DialogResult=DialogResult.Cancel};
        dialog.Controls.AddRange(new Control[]{ok,cancel});
        dialog.AcceptButton=ok;
        dialog.CancelButton=cancel;
        double Parse(TextBox box) => double.Parse(box.Text.Trim().Replace(',','.'), NumberStyles.Float,CultureInfo.InvariantCulture);
        ok.Click += (_,_) =>
        {
            try
            {
                tag.ScanMs=int.Parse(scan.Text,CultureInfo.InvariantCulture);
                tag.Gain=Parse(gain);
                tag.Offset=Parse(offset);
                tag.EngineeringUnit=unit.Text.Trim();
                tag.Deadband=Parse(band);
                tag.VerifyWrite=verify.Checked;
                TagProcessing.Validate(device,tag);
                row.Cells["Processing"].Value=tag;
                tags.InvalidateRow(row.Index);
                dialog.DialogResult=DialogResult.OK;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException) {
                MessageBox.Show(dialog,ex.Message,dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        };
        dialog.ShowDialog(this);
    }
}
