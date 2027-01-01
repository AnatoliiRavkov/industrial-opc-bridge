using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class UaSettingsForm : Form
{
    internal GatewayProject Settings { get; }

    internal UaSettingsForm(GatewayProject settings)
    {
        Settings = settings;
        Text = UiLanguage.T("Настройки OPC UA", "OPC UA settings");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ClientSize = new Size(460, 245);
        var network = new CheckBox { Text = UiLanguage.T("Доступ по сети (SignAndEncrypt)", "Network access (SignAndEncrypt)"), AutoSize = true, Location = new Point(12, 12), Checked = settings.NetworkEnabled };
        var address = new TextBox { Text = settings.UaAddress, Location = new Point(140, 42), Width = 135 };
        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = settings.UaPort, Location = new Point(140, 72), Width = 90 };
        var write = new CheckBox { Text = UiLanguage.T("Разрешить запись по сети для тегов с флажком записи", "Allow network writes to writable tags"), AutoSize = true, Location = new Point(12, 104), Checked = settings.AllowNetworkWrites };
        var hint = new Label { Text = UiLanguage.T("Для подключения по сети добавь сертификат клиента в доверенные.", "Add the client's certificate to the trusted list for network access."), AutoSize = true, Location = new Point(12, 135) };
        var limit = new NumericUpDown { Minimum=0,Maximum=65535,Value=settings.UaSessionLimit,Location=new Point(140,166),Width=90 };
        var ok = new Button { Text = "OK", Location = new Point(282, 207) };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), Location = new Point(365, 207), DialogResult = DialogResult.Cancel };
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { network, address, port, write, hint, ok, cancel,
            limit,new Label { Text=UiLanguage.T("Лимит сеансов","Session limit"),AutoSize=true,Location=new Point(12,169) },
            new Label { Text=UiLanguage.T("0 — настройка стека","0 — stack default"),AutoSize=true,Location=new Point(242,169) },
            new Label { Text = UiLanguage.T("IPv4 сервера", "Server IPv4"), AutoSize = true, Location = new Point(12, 45) },
            new Label { Text = UiLanguage.T("Порт OPC UA", "OPC UA port"), AutoSize = true, Location = new Point(12, 75) } });
        address.Enabled = write.Enabled = network.Checked;
        network.CheckedChanged += (_, _) => address.Enabled = write.Enabled = network.Checked;
        ok.Click += (_, _) =>
        {
            settings.NetworkEnabled = network.Checked;
            settings.UaAddress = address.Text.Trim();
            settings.UaPort = (int)port.Value;
            settings.UaSessionLimit = (int)limit.Value;
            settings.AllowNetworkWrites = write.Checked;
            try { settings.ListenAddress(); }
            catch (FormatException error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                address.Focus();
                return;
            }
            DialogResult = DialogResult.OK;
        };
    }
}
