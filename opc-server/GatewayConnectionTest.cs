using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private bool probingDevice;

    private async Task TestDevice()
    {
        if (runtime != null || busy || probingDevice || selected < 0) return;
        var title = probeDevice.Text;
        probingDevice = true;
        RefreshTableActions();
        try
        {
            var device = GetConfiguration();
            var name = Convert.ToString(tags.CurrentRow?.Cells["Name"].Value).Trim();
            var tag = device.Tags.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? device.Tags.FirstOrDefault();
            if (tag == null && device.Mode != Iec104Driver.Protocol)
                throw new InvalidOperationException(UiLanguage.T("Добавь хотя бы один тег с известным адресом, чтобы проверить чтение.",
                    "Add a tag at a known address to test reading."));
            var report = await Task.Run(() => Probe(device, tag));
            if (!IsDisposed) MessageBox.Show(this, report, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error)
        {
            if (!IsDisposed) MessageBox.Show(this, error.GetBaseException().Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            probingDevice = false;
            if (!IsDisposed) RefreshTableActions();
        }
    }

    private static string Probe(DeviceConfiguration device, TagConfiguration tag)
    {
        var watch = Stopwatch.StartNew();
        var diagnostics = new DeviceDiagnostics();
        using var driver = Drivers.Connect(device, diagnostics);
        driver.SetTimeout(device.TimeoutMs);
        string result;
        if (driver is Iec104Driver iec)
        {
            var points = iec.ReadInterrogation();
            if (!iec.InterrogationFinished)
                throw new TimeoutException(UiLanguage.T($"Не получено подтверждение завершения опроса станции {device.IecStation}. Сигналов получено: {points.Count}.",
                    $"Station {device.IecStation} did not confirm interrogation completion. Signals received: {points.Count}."));
            result = UiLanguage.T($"Общий опрос завершён. Сигналов получено: {points.Count}.", $"General interrogation completed. Signals received: {points.Count}.");
            if (tag != null)
                result += points.TryGetValue(tag.IecIoa, out var point)
                    ? $"\n{tag.Name} = {TagCodec.Display(point.Value)} ({point.Quality})"
                    : UiLanguage.T($"\nСигнал {tag.IecIoa} в ответе отсутствует.", $"\nSignal {tag.IecIoa} was absent from the response.");
        }
        else
        {
            if (driver is SiemensUaDriver siemens)
                return ProbeSiemens(device, tag, siemens, watch);
            try { result = $"{tag.Name} = {TagCodec.Display(driver.Read(device.Unit, tag))}"; }
            catch (Exception error) when (Drivers.IsDeviceReplyError(error))
            {
                throw new InvalidOperationException(UiLanguage.T($"Устройство ответило, но тег «{tag.Name}» прочитать не удалось.\n{error.Message}",
                    $"The device answered, but tag “{tag.Name}” could not be read.\n{error.Message}"));
            }
        }
        return $"{device.Name} · {device.Endpoint}\n{result}\n{UiLanguage.T("Время операции", "Operation time")} · {watch.ElapsedMilliseconds} ms";
    }

    private static string ProbeSiemens(DeviceConfiguration device, TagConfiguration tag, SiemensUaDriver driver, Stopwatch watch)
    {
        string stage = null;
        try
        {
            var value = driver.ReadTag(tag, step => stage = step);
            return $"{device.Name} · {device.Endpoint}\n{tag.Name} = {TagCodec.Display(value)}\n{watch.ElapsedMilliseconds} ms";
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"{stage}\n{error.GetBaseException().Message}");
        }
    }
}
