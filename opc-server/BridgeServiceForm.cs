using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.ServiceProcess;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class BridgeServiceForm : Form
{
    private readonly Label state = new() { Left = 16, Top = 25, Width = 410, Height = 25 };
    private readonly Button start = new() { Text = UiLanguage.T("Запустить службу", "Start service"), Left = 16, Top = 83, Width = 132 };
    private readonly Button stop = new() { Text = UiLanguage.T("Остановить службу", "Stop service"), Left = 154, Top = 83, Width = 143 };
    private readonly Button refresh = new() { Text = UiLanguage.T("Обновить", "Refresh"), Left = 305, Top = 83, Width = 103 };
    private readonly Button install = new() { Text = UiLanguage.T("Установить службу…", "Install service…"), Left = 16, Top = 83, Width = 180 };
    private readonly Func<GatewayProject> currentProject;
    private bool busy;
    private readonly Button monitor = new() { Left = 16, Top = 119, Width = 392, Text = UiLanguage.T("Монитор службы и применение проекта…", "Service monitor and project deployment…") };

    internal BridgeServiceForm(Func<GatewayProject> currentProject)
    {
        this.currentProject = currentProject;
        Text = UiLanguage.T("Служба Windows", "Windows service");
        Font = SystemFonts.MessageBoxFont;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(445, 159);
        Controls.Add(monitor);
        monitor.Click += (_, _) =>
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (!new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                MessageBox.Show(this, UiLanguage.T("Для монитора запустите Bridge от имени администратора.", "Run Bridge as administrator to use the monitor."), Text);
                return;
            }
            using var form = new ServiceMonitorForm(currentProject);
            form.ShowDialog(this);
            RefreshStatus();
        };
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        Controls.AddRange(new Control[] { state, start, stop, refresh, install });
        Shown += (_, _) => RefreshStatus();
        refresh.Click += (_, _) => RefreshStatus();
        start.Click += async (_, _) => await ChangeStatus(true);
        stop.Click += async (_, _) => await ChangeStatus(false);
        install.Click += async (_, _) => await InstallService();
        FormClosing += (_, args) => args.Cancel = busy;
    }

    private void RefreshStatus()
    {
        monitor.Enabled = start.Enabled = stop.Enabled = false;
        install.Visible = false;
        start.Visible = stop.Visible = true;
        refresh.Enabled = !busy;
        if (busy) return;
        try
        {
            var status = GatewayService.GetStatus();
            if (status == null)
            {
                state.Text = UiLanguage.T("Служба не установлена.", "Service is not installed.");
                start.Visible = stop.Visible = false;
                install.Visible = install.Enabled = true;
                return;
            }
            state.Text = status switch
            {
                ServiceControllerStatus.Running => UiLanguage.T("Служба работает.", "Service is running."),
                ServiceControllerStatus.Stopped => UiLanguage.T("Служба остановлена.", "Service is stopped."),
                ServiceControllerStatus.StartPending => UiLanguage.T("Служба запускается…", "Service is starting…"),
                ServiceControllerStatus.StopPending => UiLanguage.T("Служба останавливается…", "Service is stopping…"),
                ServiceControllerStatus.Paused => UiLanguage.T("Служба приостановлена.", "Service is paused."),
                _ => status.ToString(),
            };
            start.Enabled = status == ServiceControllerStatus.Stopped;
            monitor.Enabled = status == ServiceControllerStatus.Running;
            stop.Enabled = status is ServiceControllerStatus.Running or ServiceControllerStatus.Paused;
        }
        catch (Exception error) { state.Text = error.GetBaseException().Message; }
    }

    private async Task InstallService()
    {
        if (busy) return;
        busy = true;
        install.Enabled = refresh.Enabled = false;
        state.Text = UiLanguage.T("Установка службы…", "Installing the service…");
        try
        {
            var project = currentProject();
            await Task.Run(() => BridgeServiceInstaller.Install(project));
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, UiLanguage.T("Не удалось установить службу", "Service installation failed"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            busy = false;
            RefreshStatus();
        }
    }

    private async Task ChangeStatus(bool starting)
    {
        busy = true;
        RefreshStatus();
        state.Text = starting ? UiLanguage.T("Запуск службы…", "Starting the service…") : UiLanguage.T("Остановка службы…", "Stopping the service…");
        try
        {
            await Task.Run(() =>
            {
                using var command = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"),
                    $"{(starting ? "start" : "stop")} {GatewayService.SystemName}")
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                });
                if (command == null || !command.WaitForExit(15000))
                    throw new System.TimeoutException(UiLanguage.T("Windows не ответила на команду управления службой.", "Windows did not respond to the service command."));
                if (command.ExitCode != 0)
                    throw new Win32Exception(command.ExitCode);
                using var service = new ServiceController(GatewayService.SystemName);
                service.WaitForStatus(starting ? ServiceControllerStatus.Running : ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(40));
            });
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            busy = false;
            RefreshStatus();
        }
    }
}
