using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class UaCertificatesForm : Form
{
    private sealed class TrustedCertificate
    {
        internal string Path { get; }
        private readonly string name;

        internal TrustedCertificate(string path)
        {
            Path = path;
            using var certificate = new X509Certificate2(File.ReadAllBytes(path));
            name = Validity(certificate.NotBefore,certificate.NotAfter,DateTime.Now) + UiLanguage.T($"{certificate.Subject}  ·  {certificate.Thumbprint}  ·  до {certificate.NotAfter:d}", $"{certificate.Subject}  ·  {certificate.Thumbprint}  ·  expires {certificate.NotAfter:d}");
        }

        public override string ToString() => name;
    }

    internal static string Validity(DateTime start,DateTime end,DateTime now) =>
        now < start ? UiLanguage.T("[Ещё не действует] ","[Not yet valid] ") :
        now > end ? UiLanguage.T("[Истёк] ","[Expired] ") :
        end-now <= TimeSpan.FromDays(30) ? UiLanguage.T("[Истекает в течение 30 дней] ","[Expires within 30 days] ") : "";

    private readonly ListBox certificates = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly string trustedFolder;

    internal UaCertificatesForm(string dataFolder, GatewayProject settings, bool editable)
    {
        trustedFolder = Path.Combine(UaRuntime.NetworkTrusted(dataFolder), "certs");
        Text = UiLanguage.T("Сертификаты OPC UA", "OPC UA certificates");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ClientSize = new Size(680, 280);
        MinimumSize = new Size(580, 220);
        Padding = new Padding(8);
        var title = new Label { Text = UiLanguage.T("Доверенные сертификаты клиентов", "Trusted client certificates"), Dock = DockStyle.Top, Height = 23 };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var add = new Button { Text = UiLanguage.T("Добавить…", "Add…"), AutoSize = true, Enabled = editable };
        var remove = new Button { Text = UiLanguage.T("Удалить доверие", "Remove trust"), AutoSize = true, Enabled = false };
        var export = new Button { Text = UiLanguage.T("Экспорт сертификата сервера…", "Export server certificate…"), AutoSize = true, Enabled = settings.NetworkEnabled };
        var hint = new Label
        {
            Text = editable ? UiLanguage.T("Для первого экспорта запусти сервер в сетевом режиме.", "Start the server in network mode before the first export.") : UiLanguage.T("Останови сервер, чтобы изменить список доверенных.", "Stop the server to change trusted certificates."),
            Dock = DockStyle.Bottom, Height = 23,
        };
        actions.Controls.AddRange(new Control[] { add, remove, export });
        Controls.AddRange(new Control[] { certificates, title, actions, hint });
        certificates.SelectedIndexChanged += (_, _) => remove.Enabled = editable && certificates.SelectedIndex >= 0;
        add.Click += (_, _) => Run(Import);
        remove.Click += (_, _) => Run(Remove);
        export.Click += (_, _) => Run(() => Export(Path.Combine(UaRuntime.NetworkOwn(dataFolder, settings), "certs")));
        Shown += (_, _) => Run(()=>{
            RefreshCertificates();
            if(!settings.NetworkEnabled)return;
            var own=Path.Combine(UaRuntime.NetworkOwn(dataFolder,settings),"certs");
            if(!Directory.Exists(own))return;
            foreach(var path in Directory.EnumerateFiles(own,"*.der"))
            {
                using var certificate=new X509Certificate2(File.ReadAllBytes(path));
                var warning=Validity(certificate.NotBefore,certificate.NotAfter,DateTime.Now);
                if(warning.Length==0)continue;
                title.ForeColor=Color.Firebrick;
                title.Text=UiLanguage.T("Сертификат сервера ","Server certificate ")+warning+certificate.NotAfter.ToShortDateString()+
                    UiLanguage.T(" · Ниже доверенные клиенты"," · Trusted clients below");
                break;
            }
        });
    }

    private void RefreshCertificates()
    {
        certificates.Items.Clear();
        if (!Directory.Exists(trustedFolder)) return;
        foreach (var path in Directory.EnumerateFiles(trustedFolder, "*.der").OrderBy(path => path))
            certificates.Items.Add(new TrustedCertificate(path));
    }

    private void Import()
    {
        using var file = new OpenFileDialog { Filter = UiLanguage.T("Сертификаты (*.cer;*.der)|*.cer;*.der", "Certificates (*.cer;*.der)|*.cer;*.der") };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        var raw = File.ReadAllBytes(file.FileName);
        if (X509Certificate2.GetCertContentType(raw) != X509ContentType.Cert)
            throw new FormatException(UiLanguage.T("Выбери открытый сертификат приложения клиента.", "Select the client application's public certificate."));
        using var certificate = new X509Certificate2(raw);
        if (MessageBox.Show(this, Validity(certificate.NotBefore,certificate.NotAfter,DateTime.Now)+UiLanguage.T($"Доверять этому клиенту?\n\n{certificate.Subject}\n{certificate.Thumbprint}", $"Trust this client?\n\n{certificate.Subject}\n{certificate.Thumbprint}"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Directory.CreateDirectory(trustedFolder);
        File.WriteAllBytes(Path.Combine(trustedFolder, certificate.Thumbprint + ".der"), certificate.RawData);
        RefreshCertificates();
    }

    private void Remove()
    {
        if (!(certificates.SelectedItem is TrustedCertificate certificate)) return;
        if (MessageBox.Show(this, UiLanguage.T($"Удалить доверие к сертификату?\n\n{certificate}", $"Remove trust for this certificate?\n\n{certificate}"), Text, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        File.Delete(certificate.Path);
        RefreshCertificates();
    }

    private void Export(string ownFolder)
    {
        var files = Directory.Exists(ownFolder) ? Directory.GetFiles(ownFolder, "*.der") : Array.Empty<string>();
        if (files.Length == 0) throw new InvalidOperationException(UiLanguage.T("Сначала запусти сервер в сетевом режиме на выбранном IP.", "Start the server in network mode on the selected IP first."));
        var source = files[0];
        if (files.Length > 1)
        {
            using var select = new OpenFileDialog { InitialDirectory = ownFolder, Filter = UiLanguage.T("Сертификаты (*.der)|*.der", "Certificates (*.der)|*.der") };
            if (select.ShowDialog(this) != DialogResult.OK) return;
            source = files.FirstOrDefault(path => string.Equals(path, select.FileName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(UiLanguage.T("Выбери открытый сертификат сервера из предложенной папки.", "Select a public server certificate from the suggested folder."));
        }
        using var file = new SaveFileDialog { FileName = "ModbusOpcBridge.cer", Filter = UiLanguage.T("Сертификат (*.cer)|*.cer", "Certificate (*.cer)|*.cer") };
        if (file.ShowDialog(this) == DialogResult.OK) File.Copy(source, file.FileName, true);
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
