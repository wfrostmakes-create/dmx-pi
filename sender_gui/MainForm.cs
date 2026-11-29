using System.Net.Sockets;
using DmxSender.Core;

namespace DmxSender.Gui;

internal sealed class MainForm : Form
{
    private readonly DmxEngine _engine = new();
    private readonly LocalControlServer _control;
    private readonly ComboBox _protocol = new();
    private readonly TextBox _target = new();
    private readonly NumericUpDown _universe = new();
    private readonly Label _status = new();
    private readonly Button _start = new();
    private readonly Button _stop = new();
    private readonly List<(TrackBar Slider, NumericUpDown Value)> _channelControls = new();
    private readonly Font _boldFont;
    private bool _updatingControls;
    private bool _closeStarted;

    public MainForm()
    {
        Text = "DMX Network Sender";
        Width = 1040;
        Height = 820;
        MinimumSize = new Size(800, 600);
        StartPosition = FormStartPosition.CenterScreen;
        _boldFont = new Font(Font, FontStyle.Bold);
        _control = new LocalControlServer(_engine);
        _engine.FrameUpdated += ApplyFrame;
        _engine.OutputFailed += ShowOutputFailure;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(8)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 106));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        root.Controls.Add(CreateSettingsPanel(), 0, 0);
        root.Controls.Add(CreateChannelPanel(), 0, 1);

        _protocol.Items.AddRange(["Art-Net", "sACN"]);
        _protocol.SelectedIndex = 0;
        _protocol.SelectedIndexChanged += (_, _) => _universe.Minimum = _protocol.SelectedIndex == 0 ? 0 : 1;
        _target.Text = "192.168.1.50";
        _universe.Minimum = 0;
        _universe.Maximum = 63999;
        _universe.Value = 0;
        _start.Click += StartOutput;
        _stop.Click += StopOutput;

        Shown += StartControlServer;
        FormClosing += CloseAsync;
        FormClosed += (_, _) => _boldFont.Dispose();
    }

    private Control CreateSettingsPanel()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true
        };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));

        var settings = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            AutoScroll = true
        };
        settings.Controls.Add(new Label { Text = "Protocol", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
        _protocol.Width = 105;
        settings.Controls.Add(_protocol);
        settings.Controls.Add(new Label { Text = "Pi IPv4 (blank for sACN multicast)", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
        _target.Width = 150;
        settings.Controls.Add(_target);
        settings.Controls.Add(new Label { Text = "Universe", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
        _universe.Width = 100;
        settings.Controls.Add(_universe);
        _start.Text = "Start sending";
        settings.Controls.Add(_start);
        _stop.Text = "Stop";
        _stop.Enabled = false;
        settings.Controls.Add(_stop);

        _status.Dock = DockStyle.Fill;
        _status.Text = $"Stopped. Python control: 127.0.0.1:{LocalControlServer.DefaultPort}";
        panel.Controls.Add(settings, 0, 0);
        panel.Controls.Add(new Label
        {
            Text = "Adjust any channel from 0 to 255. Changes from your Python client appear here too.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 1);
        panel.Controls.Add(_status, 0, 2);
        return panel;
    }

    private Control CreateChannelPanel()
    {
        var rows = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };

        var header = new Panel { Width = 965, Height = 32, Margin = new Padding(2) };
        header.Controls.Add(new Label
        {
            Text = "CHANNEL",
            Font = _boldFont,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(2, 4),
            Width = 68,
            Height = 24
        });
        header.Controls.Add(new Label
        {
            Text = "DMX LEVEL",
            Font = _boldFont,
            TextAlign = ContentAlignment.MiddleLeft,
            Location = new Point(75, 4),
            Width = 120,
            Height = 24
        });
        header.Controls.Add(new Label
        {
            Text = "VALUE",
            Font = _boldFont,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(858, 4),
            Width = 80,
            Height = 24
        });
        rows.Controls.Add(header);

        for (var channel = 1; channel <= DmxEngine.SlotCount; channel++)
        {
            var channelNumber = channel;
            var row = new Panel { Width = 965, Height = 38, Margin = new Padding(2) };
            row.Controls.Add(new Label
            {
                Text = channelNumber.ToString("D3"),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = SystemColors.Highlight,
                ForeColor = SystemColors.HighlightText,
                BorderStyle = BorderStyle.FixedSingle,
                Font = _boldFont,
                Location = new Point(2, 7),
                Width = 68,
                Height = 24
            });
            var slider = new TrackBar
            {
                Minimum = 0,
                Maximum = 255,
                TickFrequency = 32,
                Value = 0,
                Location = new Point(75, 0),
                Width = 775,
                Height = 36
            };
            var value = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 255,
                Value = 0,
                Location = new Point(858, 7),
                Width = 80
            };
            slider.ValueChanged += (_, _) =>
            {
                if (_updatingControls)
                    return;
                _updatingControls = true;
                value.Value = slider.Value;
                _updatingControls = false;
                _engine.SetChannel(channelNumber, slider.Value);
            };
            value.ValueChanged += (_, _) =>
            {
                if (_updatingControls)
                    return;
                _updatingControls = true;
                slider.Value = (int)value.Value;
                _updatingControls = false;
                _engine.SetChannel(channelNumber, (int)value.Value);
            };
            row.Controls.Add(slider);
            row.Controls.Add(value);
            rows.Controls.Add(row);
            _channelControls.Add((slider, value));
        }

        return rows;
    }

    private void StartControlServer(object? sender, EventArgs e)
    {
        try
        {
            _control.Start();
        }
        catch (SocketException exception)
        {
            MessageBox.Show(
                $"Could not start the Python control listener on port {LocalControlServer.DefaultPort}.\n{exception.Message}",
                "DMX sender",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    private void StartOutput(object? sender, EventArgs e)
    {
        try
        {
            var protocol = _protocol.SelectedIndex == 0 ? "artnet" : "sacn";
            var target = string.IsNullOrWhiteSpace(_target.Text) ? null : _target.Text.Trim();
            _engine.StartOutput(protocol, target, (int)_universe.Value);
            _status.Text = $"Sending {protocol} universe {(int)_universe.Value} at {DmxEngine.FramesPerSecond} fps.";
            _start.Enabled = false;
            _stop.Enabled = true;
        }
        catch (Exception exception) when (exception is ArgumentException or SocketException or InvalidOperationException)
        {
            MessageBox.Show(exception.Message, "Could not start DMX output", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void StopOutput(object? sender, EventArgs e)
    {
        try
        {
            await _engine.StopOutputAsync();
            _status.Text = $"Stopped. Python control: 127.0.0.1:{LocalControlServer.DefaultPort}";
            _start.Enabled = true;
            _stop.Enabled = false;
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Could not stop DMX output", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ApplyFrame(byte[] frame)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => ApplyFrame(frame));
            return;
        }

        _updatingControls = true;
        for (var index = 0; index < frame.Length; index++)
        {
            _channelControls[index].Slider.Value = frame[index];
            _channelControls[index].Value.Value = frame[index];
        }
        _updatingControls = false;
    }

    private void ShowOutputFailure(Exception exception)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => ShowOutputFailure(exception));
            return;
        }

        _status.Text = $"DMX output stopped: {exception.Message}";
        _start.Enabled = true;
        _stop.Enabled = false;
        MessageBox.Show(exception.Message, "DMX output stopped", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private async void CloseAsync(object? sender, FormClosingEventArgs e)
    {
        if (_closeStarted)
            return;

        e.Cancel = true;
        _closeStarted = true;
        Enabled = false;
        try
        {
            await _engine.StopOutputAsync();
            await _control.DisposeAsync();
            _engine.FrameUpdated -= ApplyFrame;
            _engine.OutputFailed -= ShowOutputFailure;
            Close();
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Error while closing DMX sender", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _closeStarted = false;
            Enabled = true;
        }
    }
}
