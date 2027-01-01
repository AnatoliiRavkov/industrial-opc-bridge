using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    internal static string[] Review(GatewayProject project,GatewayProject previous)
    {
        var lines=new List<string>();
        var old=new HashSet<string>(StringComparer.Ordinal);
        var ids=new HashSet<string>(StringComparer.Ordinal);
        string Id(DeviceConfiguration d,TagConfiguration t)=>
            (Drivers.IsModbus(d.Mode)?$"{d.Name}.Unit{d.Unit}":d.Name)+"."+t.Name;
        if(previous!=null)
            foreach(var d in previous.Devices)
                foreach(var t in d.Tags)old.Add(Id(d,t));
        UaAccounts accounts=null;
        try { accounts=new UaAccounts(project); }
        catch(Exception e){lines.Add(e.Message);}
        foreach(var d in project.Devices)
        {
            var addresses=new Dictionary<string,string>();
            foreach(var t in d.Tags)
            {
                var id=Id(d,t);
                if(!ids.Add(id))lines.Add(T("Повтор NodeId ","Duplicate NodeId ")+id);
                if(!old.Contains(id))lines.Add("+ "+id);
                var address=TagAddress.Format(d.Mode,t);
                var key=d.Mode==DlmsDriver.Protocol?$"{address}/{t.DataBlock}/{t.Function}":
                    d.Mode=="S7"?$"{t.S7Area}/{(t.S7Area==S7Area.DB?t.DataBlock:0)}/{t.Address}/{t.S7Bit}":address;
                if(addresses.TryGetValue(key,out var other))
                    lines.Add(T("Общий адрес ","Shared address ")+address+" · "+other+" / "+id);
                else addresses.Add(key,id);
                if(t.Writable && !Drivers.CanWrite(d,t))lines.Add(T("Запись недоступна ","Write unavailable ")+id);
                if(project.RequireUaLogin && accounts!=null)
                {
                    var access=project.UaUsers.Select(u=>{
                        if(!u.Enabled)return u.Name+"=Disabled";
                        var right=accounts.Right(u.Name,d.Name,t.Table??"");
                        if(right==UaRight.Write && (!t.Writable || !Drivers.CanWrite(d,t)))right=UaRight.Read;
                        return u.Name+"="+right;
                    });
                    lines.Add(id+" ["+t.Table+"] "+string.Join(", ",access));
                }
            }
        }
        lines.AddRange(old.Except(ids).Select(id=>"− "+id));
        return lines.ToArray();
    }

    private void ReviewProject()
    {
        try {
            tags.EndEdit();
            var lines=Review(CaptureProject(),string.IsNullOrEmpty(savedSnapshot)?null:ProjectFiles.FromSnapshot(savedSnapshot));
            using var dialog=new Form {Text=T("Проверка проекта","Project review"),Width=840,Height=490,
                StartPosition=FormStartPosition.CenterParent,Font=Font,Icon=Icon};
            dialog.Controls.Add(new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,WordWrap=false,
                ScrollBars=ScrollBars.Both,Lines=lines.Length==0?new[]{T("Замечаний нет","No findings")}:lines});
            dialog.Controls.Add(new Label{Dock=DockStyle.Top,Height=44,Text=T(
                "NodeId относительно сохранённого проекта (+ новый, − удалённый). Права таблиц показаны без сетевых ограничений.",
                "NodeIds since last save (+ new, − removed). Table grants shown before network restrictions.")});
            dialog.ShowDialog(this);
        }catch(Exception ex){MessageBox.Show(this,ex.Message);}
    }
}
