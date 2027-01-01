using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private BackupChannel backupChannel;
    private string backupProtocol;
    private void ConfigureBackup(Form owner)
    {
        string T(string ru,string en)=>UiLanguage.T(ru,en);
        string protocol=SelectedProtocol;
        var old=backupProtocol==protocol ? backupChannel : null;
        int primaryPort=(int)(protocol switch {
            "S7"=>s7Port.Value,"FINS/UDP"=>finsPort.Value,McDriver.Protocol=>mcPort.Value,
            BacnetIpDriver.Protocol=>bacnetPort.Value,LogixDriver.Protocol=>logixPort.Value,_=>tcpPort.Value });
        using var dialog=new Form { Text=T("Резервирование","Redundancy")+" · "+protocol,Icon=Icon,Font=Font,
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            ShowInTaskbar=false,MaximizeBox=false,MinimizeBox=false,BackColor=Color.White,ClientSize=new Size(555,380) };
        var enabled=new CheckBox { Text=T("Автоматическое переключение","Automatic failover"),
            Checked=old!=null,AutoSize=true,Margin=new Padding(3,6,3,8) };
        var layout=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,Padding=new Padding(15,8,15,4),RowCount=8 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,224));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Full(Control c,int row) { layout.Controls.Add(c,0,row); layout.SetColumnSpan(c,2); }
        void Field(string label,Control c,int row)
        {
            layout.Controls.Add(new Label { Text=label,AutoSize=true,Anchor=AnchorStyles.Left },0,row);
            layout.Controls.Add(c,1,row);
        }
        var host=new TextBox { Text=old?.Endpoint ?? "",Width=270,MaxLength=253 };
        var port=new NumericUpDown { Minimum=1,Maximum=65535,Value=old?.Port ?? primaryPort };
        var id=new NumericUpDown { Minimum=0,Maximum=255,Value=old?.Unit ?? (byte)unit.Value };
        var same=new CheckBox { Text=T("Как у основного","Same as primary"),Checked=old?.Unit==null,AutoSize=true };
        id.Width=65;
        var unitPanel=new FlowLayoutPanel { AutoSize=true,WrapContents=false,Margin=Padding.Empty };
        unitPanel.Controls.AddRange(new Control[]{id,same});
        var seconds=new NumericUpDown { Minimum=1,Maximum=3600,Value=old?.CheckSeconds ?? 30 };
        var writes=new CheckBox { Text=T("Разрешить запись на резервное устройство","Allow writes to the backup device"),
            AutoSize=true,Checked=old?.AllowWrites==true,ForeColor=Color.Firebrick };
        Full(enabled,0);
        Full(new Label { Text=T("Основной","Primary")+"   "+endpoint.Text+":"+primaryPort,ForeColor=Navy,AutoEllipsis=true,
            Width=505,Height=24 },1);
        Field(T("Резервный IP или имя","Backup IP or host"),host,2);
        Field(T("Порт резерва","Backup port"),port,3);
        if (protocol=="TCP") Field("Unit ID",unitPanel,4);
        Field(T("Проверка основного, с","Primary check, s"),seconds,5);
        if (protocol is "TCP" or "S7" or "FINS/UDP" or McDriver.Protocol) Full(writes,6);
        Full(new Label { AutoSize=true,MaximumSize=new Size(508,0),ForeColor=Color.DimGray,
            Text=T("Оба устройства должны иметь одинаковую карту тегов. При сбое чтения Bridge проверит резерв. Возврат произойдёт после успешного чтения основного. Команда записи не повторяется.",
                "Both devices must use the same tag map. A communication failure during a read triggers a backup read. A successful primary read restores the primary channel. Writes are never replayed.") },7);
        void RefreshFields()
        {
            host.Enabled=port.Enabled=seconds.Enabled=unitPanel.Enabled=writes.Enabled=enabled.Checked;
            id.Enabled=!same.Checked;
        }
        enabled.CheckedChanged+=(_,_)=>RefreshFields();
        same.CheckedChanged+=(_,_)=>RefreshFields();
        RefreshFields();
        var ok=new Button { Text="OK",Width=90 };
        var cancel=new Button { Text=T("Отмена","Cancel"),Width=95,DialogResult=DialogResult.Cancel };
        StyleButton(ok,true);
        StyleButton(cancel,false);
        var bottom=new FlowLayoutPanel { Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,
            Height=49,Padding=new Padding(7),BackColor=Sidebar };
        bottom.Controls.AddRange(new Control[]{cancel,ok});
        dialog.Controls.AddRange(new Control[]{layout,bottom});
        dialog.AcceptButton=ok;
        dialog.CancelButton=cancel;
        ok.Click+=(_,_)=>{
            var candidate=enabled.Checked ? new BackupChannel { Endpoint=host.Text.Trim(),Port=(int)port.Value,
                Unit=protocol=="TCP" && !same.Checked ? (byte?)id.Value : null,
                CheckSeconds=(int)seconds.Value,AllowWrites=writes.Checked } : null;
            try
            {
                candidate?.Validate(new DeviceConfiguration { Mode=protocol,Endpoint=endpoint.Text.Trim(),
                    Port=primaryPort,Unit=(byte)unit.Value,FinsLocalPort=(int)finsLocalPort.Value });
            }
            catch (FormatException e) { MessageBox.Show(dialog,e.Message); return; }
            backupChannel=candidate;
            backupProtocol=protocol;
            dialog.DialogResult=DialogResult.OK;
        };
        dialog.ShowDialog(owner);
    }
}
