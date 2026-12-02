using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ModbusOpcServer;

internal static class BridgeServiceInstaller
{
    internal static void Install(GatewayProject project)
    {
        if (project.Devices.Length == 0)
            throw new InvalidOperationException(UiLanguage.T("Добавь хотя бы одно устройство перед установкой службы.",
                "Add at least one device before installing the service."));
        var staging = Path.Combine(Path.GetTempPath(), "industrial-opc-service-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var projectFile = Path.Combine(staging, "project.xml");
        var failure = Path.Combine(staging, "failure.txt");
        try
        {
            ProjectFiles.Save(projectFile, project);
            using var scriptStream = typeof(BridgeServiceInstaller).Assembly.GetManifestResourceStream("Install-BridgeService.ps1")
                ?? throw new InvalidOperationException(UiLanguage.T("Установщик отсутствует в сборке.", "The installer is missing from this build."));
            using var reader = new StreamReader(scriptStream);
            var script = reader.ReadToEnd();
            var package = Path.GetDirectoryName(typeof(BridgeServiceInstaller).Assembly.Location);
            string Literal(string value) => "'" + value.Replace("'", "''") + "'";
            var command = "$ErrorActionPreference = 'Stop'\r\ntry {\r\n& {\r\n" + script + "\r\n} -Project " +
                Literal(projectFile) + " -PackageRoot " + Literal(package) +
                "\r\nexit 0\r\n} catch {\r\n[IO.File]::WriteAllText(" + Literal(failure) + ", ($_ | Out-String).Trim())\r\nexit 1\r\n}\r\n";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            using var process = Process.Start(new ProcessStartInfo(shell, "-NoProfile -NonInteractive -EncodedCommand " + encoded)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process == null) throw new InvalidOperationException(UiLanguage.T("Не удалось открыть установщик.", "Could not open the installer."));
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                var reason = File.Exists(failure) ? File.ReadAllText(failure).Trim() : "";
                if (reason.Length != 0) throw new InvalidOperationException(reason);
                throw new Win32Exception(process.ExitCode);
            }
        }
        finally
        {
            try
            {
                File.Delete(projectFile);
                File.Delete(failure);
                Directory.Delete(staging);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
