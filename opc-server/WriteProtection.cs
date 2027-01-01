using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using Opc.Ua;

namespace ModbusOpcServer;

internal sealed class WritePolicy
{
    private const string Path = @"SOFTWARE\Scadora\IndustrialOpcBridge";
    private const string Value = "WriteAccessV1";
    internal enum Mode { Project, Operators, Locked }
    internal readonly Mode Access;
    internal readonly string[] Operators;

    internal WritePolicy(Mode access, string[] operators)
    {
        Access = access;
        Operators = operators.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static WritePolicy Parse(string[] values)
    {
        if (values.Length == 0 || !Enum.TryParse(values[0],out Mode mode) || mode.ToString() != values[0] ||
            !Enum.IsDefined(typeof(Mode),mode)) throw new InvalidDataException("Invalid write policy.");
        return new WritePolicy(mode,values.Skip(1).Select(s => new SecurityIdentifier(s).Value).ToArray());
    }

    internal static WritePolicy Read()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry32);
        using var key = root.OpenSubKey(Path);
        var stored = key?.GetValue(Value);
        return stored == null ? new WritePolicy(Mode.Project,Array.Empty<string>()) : Parse((string[])stored);
    }

    internal void Save()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new UnauthorizedAccessException();
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry32);
        using var key = root.CreateSubKey(Path);
        key.SetValue(Value,new[] { Access.ToString() }.Concat(Operators).ToArray(),RegistryValueKind.MultiString);
    }

    internal bool Allows(bool ua, bool admin, string sid) => Access == Mode.Project ||
        (Access == Mode.Operators && !ua && (admin || Operators.Contains(sid,StringComparer.OrdinalIgnoreCase)));

    internal static bool Permitted(bool ua)
    {
        try
        {
            var policy = Read();
            if (ua) return policy.Allows(true,false,null);
            using var identity = WindowsIdentity.GetCurrent();
            return policy.Allows(false,new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),identity.User.Value);
        }
        catch (Exception) { return false; }
    }
}

internal sealed class WriteJournal
{
    private readonly string file;
    private readonly object gate = new();
    private readonly Queue<(DateTime time,string device,string tag,object before,object after)> changes = new(500);
    private const long Limit = 2 * 1024 * 1024;
    internal WriteJournal(string folder) => file = Path.Combine(folder,"tag-writes.log");

    private static string Clean(string text)
    {
        if (text == null) return "";
        if (text.Length > 512) text = text.Substring(0,512) + "…";
        return new string(text.Select(c => System.Xml.XmlConvert.IsXmlChar(c) ? c : '�').ToArray());
    }

    private void Append(XElement entry)
    {
        lock (gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            if (File.Exists(file) && new FileInfo(file).Length >= Limit)
            {
                if (File.Exists(file + ".1")) File.Replace(file,file + ".1",null);
                else File.Move(file,file + ".1");
            }
            File.AppendAllText(file,entry.ToString(SaveOptions.DisableFormatting) + Environment.NewLine,new UTF8Encoding(false));
        }
    }

    internal void Observe(string device, string tag, ref object previous, object value)
    {
        var before = previous;
        previous = value;
        if (before == null || value == null || Equals(before,value)) return;
        lock (changes)
        {
            if (changes.Count == 500) changes.Dequeue();
            changes.Enqueue((DateTime.UtcNow,device,tag,before,value));
        }
    }

    internal XElement Recent()
    {
        var result = new XElement("writes");
        lock (gate)
        {
            var rows = new Queue<XElement>();
            foreach (var path in new[] {file + ".1",file})
            {
                if (!File.Exists(path)) continue;
                foreach (var line in File.ReadLines(path))
                {
                    XElement entry;
                    try { entry = XElement.Parse(line); }
                    catch (System.Xml.XmlException) { continue; }
                    if (entry.Name != "write") continue;
                    if (rows.Count == 500) rows.Dequeue();
                    rows.Enqueue(entry);
                }
            }
            result.Add(rows.Reverse());
        }
        (DateTime time,string device,string tag,object before,object after)[] snapshot;
        lock (changes) snapshot = changes.ToArray();
        foreach (var change in Enumerable.Reverse(snapshot))
            result.Add(new XElement("change",new XAttribute("utc",change.time),
                new XAttribute("device",Clean(change.device)),new XAttribute("tag",Clean(change.tag)),
                new XAttribute("old",Clean(TagCodec.Display(change.before))),new XAttribute("new",Clean(TagCodec.Display(change.after)))));
        return result;
    }

    internal ServiceResult Execute(string source, string device, string tag, string previous, string requested,
        bool allowed, bool good, string expected, Func<ServiceResult> perform)
    {
        var entry = new XElement("write",new XAttribute("utc",DateTime.UtcNow),new XAttribute("user",Clean(source)),
            new XAttribute("device",Clean(device)),new XAttribute("tag",Clean(tag)),new XAttribute("old",Clean(previous)),
            new XAttribute("new",Clean(requested)),new XAttribute("id",Guid.NewGuid().ToString("N")));
        var reason = !allowed ? "Denied" : !good ? "Bad quality" :
            expected != null && expected != previous ? "Changed" : null;
        entry.SetAttributeValue("result",reason ?? "Requested");
        try { Append(entry); }
        catch (Exception)
        {
            return new ServiceResult(StatusCodes.BadResourceUnavailable,new LocalizedText(
                UiLanguage.T("Журнал недоступен. Запись отменена.","Write log unavailable. Write cancelled.")));
        }
        if (!allowed) return StatusCodes.BadUserAccessDenied;
        if (reason != null) return new ServiceResult(StatusCodes.BadInvalidState,new LocalizedText(
            UiLanguage.T("Показание изменилось или качество не Good. Обновите данные.","Value changed or quality is not Good. Refresh the value.")));
        string outcome = "Exception";
        try
        {
            var result = perform();
            outcome = ServiceResult.IsBad(result) ? result.StatusCode.ToString() : "Good";
            return result;
        }
        finally
        {
            entry.SetAttributeValue("result",outcome);
            entry.SetAttributeValue("utc",DateTime.UtcNow);
            try { Append(entry); }
            catch (Exception) { /* Never report an already executed write as safe to retry. The request remains on disk. */ }
        }
    }
}
