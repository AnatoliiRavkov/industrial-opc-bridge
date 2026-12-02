using System;
using System.Diagnostics;

namespace ModbusOpcServer;

internal sealed class DeviceDiagnostics
{
    private readonly object gate = new();
    private long reads, writes, errors;
    private long responses, reconnects;
    private long finsSent;
    private DateTime? lastSuccess;
    private long lastDuration;
    private string lastError;
    private int s7Tags;
    private long s7Requests, s7PreviousRequests, s7CycleRequests;
    private double s7CycleMs;
    private readonly System.Collections.Generic.List<string> s7Fallbacks = new();

    internal void SetS7Tags(int count) { lock (gate) s7Tags = count; }
    internal void S7Request() { lock (gate) s7Requests++; }
    internal void S7Fallback(string address) { lock (gate) s7Fallbacks.Add(address); }
    internal void CompleteS7Cycle(double elapsedMs)
    {
        lock (gate)
        {
            s7CycleRequests = s7Requests - s7PreviousRequests;
            s7PreviousRequests = s7Requests;
            s7CycleMs = elapsedMs;
        }
    }
    internal (int tags, long requests, string[] fallbacks, long cycleRequests, double cycleMs) S7Snapshot()
    {
        lock (gate) return (s7Tags, s7Requests, s7Fallbacks.ToArray(), s7CycleRequests, s7CycleMs);
    }

    private string reportState;
    private DateTime? lastReport;
    private long reports, badReports;

    internal void SetReportState(string value)
    {
        lock (gate) reportState = value;
    }

    internal void ReportReceived(bool bad = false)
    {
        lock (gate)
        {
            lastReport = DateTime.Now;
            reports++;
            if (bad) badReports++;
        }
    }

    internal (string state, DateTime? timestamp, long count, long bad) ReportSnapshot()
    {
        lock (gate) return (reportState, lastReport, reports, badReports);
    }
    private string state = UiLanguage.T("Ожидание", "Waiting");

    internal void FinsDatagramSent() => System.Threading.Interlocked.Increment(ref finsSent);

    internal long FinsSent => System.Threading.Interlocked.Read(ref finsSent);

    internal void Reconnecting()
    {
        lock (gate) reconnects++;
    }

    internal long Start(bool write)
    {
        lock (gate)
        {
            if (write) writes++;
            else reads++;
        }
        return Stopwatch.GetTimestamp();
    }

    internal void Complete(long started, Exception error)
    {
        var elapsed = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        lock (gate)
        {
            lastDuration = (long)Math.Round(elapsed);
            if (error == null || Drivers.IsDeviceReplyError(error)) responses++;
            if (error == null)
            {
                state = UiLanguage.T("На связи", "Connected");
                lastSuccess = DateTime.Now;
            }
            else
            {
                errors++;
                lastError = error.GetBaseException().Message;
                state = error is FinsReplyException ? UiLanguage.T("Ответ с ошибкой FINS", "FINS error response")
                    : error is McReplyException ? UiLanguage.T("Ответ с ошибкой MC/SLMP", "MC/SLMP error response")
                    : error is ModbusReplyException ? UiLanguage.T("Исключение Modbus", "Modbus exception") : UiLanguage.T("Ошибка связи", "Communication error");
            }
        }
    }

    internal (long reads, long writes, long errors, long duration, DateTime? success, string state, string lastError, long responses, long reconnects) Snapshot()
    {
        lock (gate) return (reads, writes, errors, lastDuration, lastSuccess, state, lastError, responses, reconnects);
    }
}
