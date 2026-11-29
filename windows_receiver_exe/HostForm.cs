using System.Diagnostics;

namespace DmxPiReceiver;

internal sealed class HostForm : Form
{
    private readonly Label _status = new();
    private readonly AppServer _server;
    private bool _closeStarted;

    public HostForm()
    {
        Text = "DMX Receiver Setup";
        Width = 480;
        Height = 210;
        MinimumSize = new Size(420, 190);
        StartPosition = FormStartPosition.CenterScreen;
        _server = new AppServer();
        _server.Receiver.StateChanged += UpdateStatus;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 1,
            RowCount = 3
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = "DMX Receiver is ready",
            Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);

        var openPage = new Button { Text = "Open setup page", AutoSize = true };
        openPage.Click += (_, _) => OpenSetupPage();
        layout.Controls.Add(openPage, 0, 1);

        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.TopLeft;
        _status.Text = "Starting local setup server…";
        layout.Controls.Add(_status, 0, 2);
        Controls.Add(layout);

        Shown += StartServer;
        FormClosing += StopServer;
    }

    private async void StartServer(object? sender, EventArgs e)
    {
        try
        {
            await _server.StartAsync();
            _status.Text = "Setup page: http://127.0.0.1:8080\r\nUse this PC's IP address to open the page from another device on your private network.";
            OpenSetupPage();
        }
        catch (Exception exception)
        {
            _status.Text = exception.Message;
            MessageBox.Show(exception.Message, "Could not start DMX setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenSetupPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo("http://127.0.0.1:8080") { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            MessageBox.Show($"Open http://127.0.0.1:8080 in your browser.\n\n{exception.Message}",
                "Could not open browser", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void UpdateStatus(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateStatus(message));
            return;
        }

        _status.Text = message;
    }

    private async void StopServer(object? sender, FormClosingEventArgs e)
    {
        if (_closeStarted)
            return;
        e.Cancel = true;
        _closeStarted = true;
        Enabled = false;
        _server.Receiver.StateChanged -= UpdateStatus;
        try
        {
            await _server.DisposeAsync();
            Close();
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Could not stop DMX receiver", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _closeStarted = false;
            Enabled = true;
        }
    }
}
