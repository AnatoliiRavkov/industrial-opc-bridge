using System.Collections.Generic;
using System.Linq;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ModbusOpcServer;

internal sealed partial class Iec61850Driver
{
    internal static bool ValidReportReference(string reference) =>
        !string.IsNullOrWhiteSpace(reference) && reference.IndexOf('/') > 0 &&
        (reference.Contains(".RP.") || reference.Contains(".BR."));

    internal static string ReportSymbol(string reference)
    {
        if (string.IsNullOrEmpty(reference)) return "";
        var slash = reference.IndexOf('/');
        var items = slash >= 0 ? reference.Substring(slash + 1).Split('$') : Array.Empty<string>();
        if (items.Length >= 3 && items[1].Length == 2)
            return reference.Substring(0, slash + 1) + items[0] + "." + string.Join(".", items, 2, items.Length - 2) + "@" + items[1];
        if (reference.Length >= 4 && reference[reference.Length - 4] == '[' && reference.EndsWith("]", StringComparison.Ordinal))
            return reference.Substring(0, reference.Length - 4) + "@" + reference.Substring(reference.Length - 3, 2);
        return reference.Contains("@") ? reference : reference + "@MX";
    }

#if IEC61850_MMS
    private sealed class ReportSubscription : IDisposable
    {
        private readonly IntPtr connection;
        private readonly string reference;
        private IntPtr block;
        private readonly Native.ReportCallback callback;
        private bool installed, enabled;
        private string[] members;
        private readonly Action<string, object, DateTime> onValue;
        internal string[] Members => members;

        internal ReportSubscription(IntPtr connection, string reference, Action<string> receive, Action<string, object, DateTime> onValue = null)
        {
            this.connection = connection;
            this.reference = reference;
            this.onValue = onValue;
            callback = (_, report) =>
            {
                try
                {
                    var values = Native.ClientReport_getDataSetValues(report);
                    if (values == IntPtr.Zero) return;
                    var count = Math.Min(Native.MmsValue_getArraySize(values), 4096u);
                    var buffer = receive == null ? null : new StringBuilder(2048);
                    var timestamp = DateTime.UtcNow;
                    if (Native.ClientReport_hasTimestamp(report))
                    {
                        var milliseconds = Native.ClientReport_getTimestamp(report);
                        if (milliseconds <= 253402300799999) timestamp = DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds).UtcDateTime;
                    }
                    for (var index = 0; index < count; index++)
                    {
                        var reason = Native.ClientReport_getReasonForInclusion(report, index);
                        if (reason == 0) continue;
                        var value = Native.MmsValue_getElement(values, index);
                        if (value == IntPtr.Zero) continue;
                        var dataReference = Marshal.PtrToStringAnsi(Native.ClientReport_getDataReference(report, index));
                        if (onValue != null)
                        {
                            var symbol = index < members.Length ? ReportSymbol(members[index]) : ReportSymbol(dataReference);
                            if (symbol.Length != 0) onValue(symbol, ReportScalar(value), timestamp);
                        }
                        if (receive == null) continue;
                        buffer.Clear();
                        Native.MmsValue_printToBuffer(value, buffer, buffer.Capacity);
                        var name = dataReference ?? $"#{index + 1}";
                        var cause = (reason & 1) != 0 ? "dchg" : (reason & 2) != 0 ? "qchg" :
                            (reason & 4) != 0 ? "dupd" : (reason & 8) != 0 ? "integrity" :
                            (reason & 16) != 0 ? "GI" : "report";
                        receive($"{DateTime.Now:HH:mm:ss.fff}   [{cause}]   {name} = {buffer}");
                    }
                }
                catch (Exception) { /* Exceptions must not cross the native callback. */ }
            };
        }

        internal void Start()
        {
            block = Native.IedConnection_getRCBValues(connection, out var error, reference, IntPtr.Zero);
            if (block == IntPtr.Zero || error != 0) throw new IOException($"IEC 61850 RCB read error {error}.");
            if (Native.ClientReportControlBlock_getRptEna(block))
                throw new InvalidOperationException(UiLanguage.T("Этот блок отчётов уже включён. Выбери свободный RCB.", "This report block is already enabled. Choose an unused RCB."));
            if (onValue != null)
            {
                var dataset = Marshal.PtrToStringAnsi(Native.ClientReportControlBlock_getDataSetReference(block));
                if (string.IsNullOrEmpty(dataset)) throw new IOException("IEC 61850 RCB has no dataset.");
                var directory = Native.IedConnection_getDataSetDirectory(connection, out error, dataset, IntPtr.Zero);
                members = ReadDirectory(directory, error);
            }
            Native.IedConnection_installReportHandler(connection, reference, Native.ClientReportControlBlock_getRptId(block), callback, IntPtr.Zero);
            installed = true;
            Native.ClientReportControlBlock_setRptEna(block, true);
            Native.IedConnection_setRCBValues(connection, out error, block, 2, true);
            if (error != 0) throw new IOException($"IEC 61850 enable report error {error}.");
            enabled = true;
            if ((Native.ClientReportControlBlock_getTrgOps(block) & 16) != 0)
            {
                Native.ClientReportControlBlock_setGI(block, true);
                Native.IedConnection_setRCBValues(connection, out _, block, 1024, true);
            }
        }

        public void Dispose()
        {
            if (block == IntPtr.Zero) return;
            try
            {
                if (enabled && Native.IedConnection_getState(connection) == 2)
                {
                    Native.ClientReportControlBlock_setRptEna(block, false);
                    Native.IedConnection_setRCBValues(connection, out _, block, 2, true);
                }
            }
            finally
            {
                if (installed) Native.IedConnection_uninstallReportHandler(connection, reference);
                Native.ClientReportControlBlock_destroy(block);
                block = IntPtr.Zero;
                GC.KeepAlive(callback);
            }
        }
    }

    internal IDisposable SubscribeReports(string reference, Action<string> receive)
    {
        return Subscribe(reference, receive, null);
    }

    internal IDisposable SubscribeValues(string reference, Action<string, object, DateTime> receive, out string[] members)
    {
        var subscription = Subscribe(reference, null, receive);
        members = subscription.Members;
        return subscription;
    }

    private ReportSubscription Subscribe(string reference, Action<string> receive, Action<string, object, DateTime> onValue)
    {
        if (!ValidReportReference(reference))
            throw new FormatException("RCB example: IEDLD0/LLN0.RP.Report01.");
        Connect();
        var subscription = new ReportSubscription(connection, reference, receive, onValue);
        try { subscription.Start(); return subscription; }
        catch { subscription.Dispose(); throw; }
    }

    private static partial class Native
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void ReportCallback(IntPtr parameter, IntPtr report);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr IedConnection_getRCBValues(IntPtr self, out int error, string reference, IntPtr block);
        [DllImport(Library, CallingConvention = Call)] internal static extern void IedConnection_setRCBValues(IntPtr self, out int error, IntPtr block, uint mask, [MarshalAs(UnmanagedType.I1)] bool singleRequest);
        [DllImport(Library, CallingConvention = Call)] internal static extern void IedConnection_installReportHandler(IntPtr self, string reference, IntPtr reportId, ReportCallback callback, IntPtr parameter);
        [DllImport(Library, CallingConvention = Call)] internal static extern void IedConnection_uninstallReportHandler(IntPtr self, string reference);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr ClientReportControlBlock_getRptId(IntPtr block);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr ClientReportControlBlock_getDataSetReference(IntPtr block);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr IedConnection_getDataSetDirectory(IntPtr self, out int error, string dataset, IntPtr deletable);
        [DllImport(Library, CallingConvention = Call)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool ClientReportControlBlock_getRptEna(IntPtr block);
        [DllImport(Library, CallingConvention = Call)] internal static extern void ClientReportControlBlock_setRptEna(IntPtr block, [MarshalAs(UnmanagedType.I1)] bool enabled);
        [DllImport(Library, CallingConvention = Call)] internal static extern int ClientReportControlBlock_getTrgOps(IntPtr block);
        [DllImport(Library, CallingConvention = Call)] internal static extern void ClientReportControlBlock_setGI(IntPtr block, [MarshalAs(UnmanagedType.I1)] bool enabled);
        [DllImport(Library, CallingConvention = Call)] internal static extern void ClientReportControlBlock_destroy(IntPtr block);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr ClientReport_getDataSetValues(IntPtr report);
        [DllImport(Library, CallingConvention = Call)] internal static extern int ClientReport_getReasonForInclusion(IntPtr report, int index);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr ClientReport_getDataReference(IntPtr report, int index);
        [DllImport(Library, CallingConvention = Call)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool ClientReport_hasTimestamp(IntPtr report);
        [DllImport(Library, CallingConvention = Call)] internal static extern ulong ClientReport_getTimestamp(IntPtr report);
        [DllImport(Library, CallingConvention = Call)] internal static extern uint MmsValue_getArraySize(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr MmsValue_getElement(IntPtr value, int index);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr MmsValue_printToBuffer(IntPtr value, StringBuilder buffer, int size);
    }
}

internal sealed partial class Iec61850Driver
{
    internal string[] FindReportBlocks()
    {
        Connect();
        var directory = Native.IedConnection_getLogicalDeviceList(connection, out var error);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in ReadDirectory(directory, error))
        {
            var variables = Native.IedConnection_getLogicalDeviceVariables(connection, out error, device);
            foreach (var variable in ReadDirectory(variables, error))
            {
                var parts = variable.Split('$');
                if (parts.Length >= 3 && (parts[1] == "BR" || parts[1] == "RP"))
                    result.Add(device + "/" + string.Join(".", parts.Take(3)));
            }
        }
        return result.OrderBy(item => item, StringComparer.Ordinal).ToArray();
    }

    internal (string Dataset, bool Enabled, string[] Members) InspectReportBlock(string reference)
    {
        if (!ValidReportReference(reference)) throw new FormatException("Invalid RCB reference.");
        Connect();
        var block = Native.IedConnection_getRCBValues(connection, out var error, reference, IntPtr.Zero);
        try
        {
            if (block == IntPtr.Zero || error != 0) throw new System.IO.IOException($"IEC 61850 RCB read error {error}.");
            var dataset = Marshal.PtrToStringAnsi(Native.ClientReportControlBlock_getDataSetReference(block));
            if (string.IsNullOrEmpty(dataset)) throw new System.IO.IOException("The RCB has no dataset.");
            var directory = Native.IedConnection_getDataSetDirectory(connection, out error, dataset, IntPtr.Zero);
            return (dataset, Native.ClientReportControlBlock_getRptEna(block), ReadDirectory(directory, error));
        }
        finally { if (block != IntPtr.Zero) Native.ClientReportControlBlock_destroy(block); }
    }
}


#else
    internal IDisposable SubscribeValues(string reference, Action<string, object, DateTime> receive, out string[] members) =>
        throw new NotSupportedException(UnavailableMessage);
    internal IDisposable SubscribeReports(string reference, Action<string> receive) =>
        throw new NotSupportedException(UnavailableMessage);
    internal string[] FindReportBlocks() => throw new NotSupportedException(UnavailableMessage);
    internal (string Dataset, bool Enabled, string[] Members) InspectReportBlock(string reference) =>
        throw new NotSupportedException(UnavailableMessage);
}
#endif