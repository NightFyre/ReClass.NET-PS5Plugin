using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PS5Plugin.Forms
{
	internal sealed class ConnectionForm : Form
	{
		private readonly TextBox address = new TextBox { Dock = DockStyle.Fill };
		private readonly NumericUpDown port = new NumericUpDown { Dock = DockStyle.Fill, Minimum = 1, Maximum = 65535 };
		private readonly Button connect = new Button { Text = "Connect", AutoSize = true };
		private readonly Button cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
		private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(380, 0) };
		private bool busy;

		public ConnectionForm(string host, int debugPort)
		{
			Text = "Connect to PS5Debug";
			StartPosition = FormStartPosition.CenterParent;
			FormBorderStyle = FormBorderStyle.FixedDialog;
			MaximizeBox = false;
			MinimizeBox = false;
			ShowInTaskbar = false;
			AutoScaleMode = AutoScaleMode.Font;
			AutoSize = true;
			AutoSizeMode = AutoSizeMode.GrowAndShrink;

			address.Text = host;
			port.Value = debugPort;
			var layout = new TableLayoutPanel
			{
				AutoSize = true,
				Dock = DockStyle.Fill,
				Padding = new Padding(12),
				ColumnCount = 2
			};
			layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 290));
			layout.Controls.Add(new Label { Text = "PS5 IP address", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 0);
			layout.Controls.Add(address, 1, 0);
			layout.Controls.Add(new Label { Text = "Debug port", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 1);
			layout.Controls.Add(port, 1, 1);
			layout.Controls.Add(status, 0, 2);
			layout.SetColumnSpan(status, 2);
			var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
			buttons.Controls.Add(connect);
			buttons.Controls.Add(cancel);
			layout.Controls.Add(buttons, 0, 3);
			layout.SetColumnSpan(buttons, 2);
			Controls.Add(layout);
			AcceptButton = connect;
			CancelButton = cancel;
			connect.Click += ConnectAsync;
		}

		public string Address { get; private set; }
		public int Port { get; private set; }
		public PS5DebugClient Connection { get; private set; }

		private async void ConnectAsync(object sender, EventArgs e)
		{
			if (!IPAddress.TryParse(address.Text.Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
			{
				status.Text = "Enter the PS5's IPv4 address.";
				address.Focus();
				return;
			}

			Address = ip.ToString();
			Port = (int)port.Value;
			busy = true;
			address.Enabled = port.Enabled = connect.Enabled = cancel.Enabled = false;
			status.Text = "Connecting…";
			try
			{
				Connection = await Task.Run(() =>
				{
					var client = PS5DebugClient.Connect(Address, Port);
					try
					{
						client.ListProcesses();
						return client;
					}
					catch
					{
						client.Dispose();
						throw;
					}
				});
			}
			catch (Exception ex) when (ex is IOException || ex is SocketException || ex is InvalidDataException)
			{
				status.Text = ex.Message;
			}
			finally
			{
				busy = false;
				address.Enabled = port.Enabled = connect.Enabled = cancel.Enabled = true;
			}
			if (Connection != null)
			{
				DialogResult = DialogResult.OK;
			}
		}

		protected override void OnFormClosing(FormClosingEventArgs e)
		{
			base.OnFormClosing(e);
			e.Cancel |= busy;
		}
	}
}
