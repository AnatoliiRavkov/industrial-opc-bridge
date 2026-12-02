using System;
using System.Drawing;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private bool siemensSecure;
    private readonly CheckBox siemensSubscribe = new() { AutoSize = true, Text = UiLanguage.T("Подписка на изменения", "Subscribe to changes") };
    private string siemensCertificate, siemensUser, siemensPassword;
    private readonly Button siemensSecurity = new() { AutoSize = true, Text = UiLanguage.T("Защита OPC UA…", "OPC UA security…") };

    private void EditSiemensSecurity()
    {
        using var form = new Form { Text = UiLanguage.T("Защита OPC UA ПЛК", "PLC OPC UA security"), Font = Font,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(630, 325), MinimizeBox = false };
        var secure = new CheckBox { Text = "SignAndEncrypt", Checked = siemensSecure, AutoSize = true };
        var user = new TextBox { Width = 205, Text = siemensUser ?? "" };
        var password = new TextBox { Width = 205, UseSystemPasswordChar = true };
        var certificateText = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        var inspect = new Button { Text = UiLanguage.T("Сертификат с ПЛК…", "Get PLC certificate…"), AutoSize = true };
        var import = new Button { Text = UiLanguage.T("Импорт сертификата…", "Import certificate…"), AutoSize = true };
        var export = new Button { Text = UiLanguage.T("Экспорт сертификата клиента…", "Export client certificate…"), AutoSize = true };
        var clear = new Button { Text = UiLanguage.T("Отозвать доверие", "Revoke trust"), AutoSize = true };
        var ok = new Button { Text = UiLanguage.T("Применить", "Apply"), AutoSize = true };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 105, Padding = new Padding(8) };
        top.Controls.Add(secure);
        top.SetFlowBreak(secure, true);
        top.Controls.AddRange(new Control[] {
            new Label { Text = UiLanguage.T("Пользователь", "User"), AutoSize = true, Margin = new Padding(0, 7, 3, 0) }, user,
            new Label { Text = UiLanguage.T("Пароль", "Password"), AutoSize = true, Margin = new Padding(4, 7, 3, 0) }, password,
        });
        top.SetFlowBreak(password, true);
        top.Controls.Add(new Label { AutoSize = true, Text = UiLanguage.T(
            "Пустой пользователь означает анонимный вход. Пустой пароль сохраняет ранее заданный для того же пользователя.",
            "An empty user selects anonymous login. Leave the password blank to keep it for the same user.") });
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 66, Padding = new Padding(8) };
        buttons.Controls.AddRange(new Control[] { inspect, import, export, clear });
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(5), FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.AddRange(new Control[] { cancel, ok });
        form.Controls.AddRange(new Control[] { certificateText, footer, buttons, top });
        form.CancelButton = cancel;
        form.AcceptButton = ok;
        var trusted = siemensCertificate;
        var working = false;
        form.FormClosing += (_, e) => e.Cancel = working;
        string CertificateInfo(byte[] raw)
        {
            using var certificate = new X509Certificate2(raw);
            return certificate.Subject + "\r\nSHA-256  " + SiemensUaDriver.Fingerprint(certificate.RawData) +
                "\r\n" + UiLanguage.T("Действует до ", "Expires ") + certificate.NotAfter.ToString("yyyy-MM-dd HH:mm");
        }
        void ShowTrust() => certificateText.Text = string.IsNullOrEmpty(trusted)
            ? UiLanguage.T("Сертификат ПЛК ещё не добавлен.", "No trusted PLC certificate.") : CertificateInfo(Convert.FromBase64String(trusted));
        void Trust(byte[] raw)
        {
            using var cert = new X509Certificate2(raw);
            if (MessageBox.Show(form, UiLanguage.T("Сверь SHA-256 с сертификатом ПЛК. Добавить в доверенные?\r\n\r\n",
                "Verify SHA-256 against the PLC certificate. Trust this certificate?\r\n\r\n") + CertificateInfo(cert.RawData),
                form.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            trusted = Convert.ToBase64String(cert.RawData);
            secure.Checked = true;
            ShowTrust();
        }
        async Task Run(Func<Task> action)
        {
            working = true;
            top.Enabled = buttons.Enabled = footer.Enabled = false;
            try { await action(); }
            catch (Exception error) { MessageBox.Show(form, error.GetBaseException().Message, form.Text); }
            finally { working = false; top.Enabled = buttons.Enabled = footer.Enabled = true; }
        }
        inspect.Click += async (_, _) => await Run(async () => Trust(await SiemensUaDriver.GetServerCertificate(endpoint.Text.Trim())));
        import.Click += async (_, _) => await Run(() =>
        {
            using var file = new OpenFileDialog { Filter = "Certificate (*.cer;*.der)|*.cer;*.der" };
            if (file.ShowDialog(form) == DialogResult.OK)
            {
                var raw = File.ReadAllBytes(file.FileName);
                if (X509Certificate2.GetCertContentType(raw) != X509ContentType.Cert)
                    throw new FormatException("Select a public .cer or .der certificate.");
                Trust(raw);
            }
            return Task.CompletedTask;
        });
        export.Click += async (_, _) => await Run(async () =>
        {
            var raw = await SiemensUaDriver.GetClientCertificate();
            using var file = new SaveFileDialog { Filter = "Certificate (*.cer)|*.cer", FileName = "IndustrialOpcBridge-client.cer" };
            if (file.ShowDialog(form) == DialogResult.OK) File.WriteAllBytes(file.FileName, raw);
        });
        clear.Click += (_, _) => { trusted = null; ShowTrust(); };
        ok.Click += (_, _) =>
        {
            try
            {
                var name = user.Text.Trim();
                var encrypted = string.Equals(name, siemensUser, StringComparison.Ordinal) ? siemensPassword : null;
                if (!secure.Checked && name.Length != 0) throw new InvalidOperationException("Login requires SignAndEncrypt.");
                if (name.Length != 0 && password.Text.Length != 0) encrypted = SiemensUaDriver.ProtectPassword(password.Text);
                if (name.Length != 0 && string.IsNullOrEmpty(encrypted))
                    throw new InvalidOperationException(UiLanguage.T("Введи пароль пользователя.", "Enter the user's password."));
                siemensSecure = secure.Checked;
                siemensCertificate = trusted;
                siemensUser = name;
                siemensPassword = name.Length != 0 ? encrypted : null;
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception error) { MessageBox.Show(form, error.Message, form.Text); }
        };
        ShowTrust();
        form.ShowDialog(this);
    }
}
