using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using PS5Plugin.Forms;
using ReClassNET.Logger;
using ReClassNET.Plugins;

namespace PS5Plugin
{
	public sealed class PS5PluginExt : Plugin
	{
		private const string Provider = "PS5Debug";
		private const string DefaultProvider = "Default";
		private static readonly string SettingsPath = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"ReClass.NET-PS5Plugin", "endpoint.txt");

		private IPluginHost host;
		private PS5Session session;
		private ToolStripMenuItem menu;
		private ToolStripMenuItem connect;
		private ToolStripMenuItem disconnect;
		private ToolStripMenuItem writes;
		private string address = string.Empty;
		private int port = 744;

		public override bool Initialize(IPluginHost host)
		{
			if (IntPtr.Size != 8)
			{
				return false;
			}

			this.host = host ?? throw new ArgumentNullException(nameof(host));
			LoadEndpoint();
			session = new PS5Session(Log);
			host.Process.CoreFunctions.RegisterFunctions(Provider, new PS5NativeCore(session, Log));

			connect = new ToolStripMenuItem("Connect…", null, Connect);
			disconnect = new ToolStripMenuItem("Disconnect", null, Disconnect);
			var checkProcesses = new ToolStripMenuItem("Check process list…", null, CheckProcesses);
			writes = new ToolStripMenuItem("Enable writes for attached process", null, ToggleWrites);
			menu = new ToolStripMenuItem("PS5Debug");
			menu.DropDownItems.AddRange(new ToolStripItem[] { connect, disconnect, checkProcesses, new ToolStripSeparator(), writes });
			menu.DropDownOpening += RefreshMenu;
			host.MainWindow.MainMenu.Items.Add(menu);
			return true;
		}

		private bool ProviderActive => host.Process.CoreFunctions.CurrentFunctionsProvider == Provider;

		private void RefreshMenu(object sender, EventArgs e)
		{
			connect.Text = session.Connected ? "Reconnect…" : "Connect…";
			disconnect.Enabled = session.Connected || ProviderActive;
			writes.Enabled = ProviderActive && session.Connected && host.Process.UnderlayingProcess != null;
			writes.Checked = session.WritesEnabled;
		}

		private void Connect(object sender, EventArgs e)
		{
			using (var form = new ConnectionForm(address, port))
			{
				if (form.ShowDialog(host.MainWindow) != DialogResult.OK)
				{
					return;
				}

				var process = host.Process;
				try
				{
					process.Close();
					process.UpdateProcessInformations();
					session.UseConnection(form.Connection, $"{form.Address}:{form.Port}");
				}
				catch
				{
					form.Connection.Dispose();
					throw;
				}
				process.CoreFunctions.SetActiveFunctionsProvider(Provider);
				address = form.Address;
				port = form.Port;
				SaveEndpoint();
			}
		}

		private void Disconnect(object sender, EventArgs e)
		{
			if (ProviderActive)
			{
				host.Process.Close();
				host.Process.UpdateProcessInformations();
				host.Process.CoreFunctions.SetActiveFunctionsProvider(DefaultProvider);
			}
			session.Disconnect();
			Log("Disconnected.", false);
		}

		private async void CheckProcesses(object sender, EventArgs e)
		{
			var item = (ToolStripMenuItem)sender;
			item.Enabled = false;
			try
			{
				var result = await Task.Run(session.DescribeProcessList);
				if (host != null)
				{
					string endpoint = string.IsNullOrEmpty(address) ? string.Empty : $"Configured endpoint {address}:{port}\n";
					MessageBox.Show(host.MainWindow, endpoint + $"Active provider {host.Process.CoreFunctions.CurrentFunctionsProvider}\n\n" + result,
						"PS5Debug process list", MessageBoxButtons.OK, MessageBoxIcon.Information);
				}
			}
			finally
			{
				item.Enabled = true;
			}
		}

		private void ToggleWrites(object sender, EventArgs e)
		{
			if (!ProviderActive)
			{
				return;
			}
			if (session.WritesEnabled)
			{
				session.SetWrites(false);
				return;
			}

			var result = MessageBox.Show(host.MainWindow,
				$"Allow memory edits in {host.Process.UnderlayingProcess?.Name}? Changes take effect immediately.",
				"Enable PS5 memory writes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
			if (result == DialogResult.Yes && !session.SetWrites(true))
			{
				MessageBox.Show(host.MainWindow, "Select an accessible PS5 process before enabling writes.",
					"PS5Debug", MessageBoxButtons.OK, MessageBoxIcon.Information);
			}
		}

		private void LoadEndpoint()
		{
			try
			{
				if (!File.Exists(SettingsPath))
				{
					return;
				}
				var lines = File.ReadAllLines(SettingsPath);
				if (lines.Length == 2 && int.TryParse(lines[1], out int parsed) && parsed > 0 && parsed <= 65535)
				{
					address = lines[0];
					port = parsed;
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				Log($"Could not load endpoint settings. {ex.Message}", true);
			}
		}

		private void SaveEndpoint()
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
				File.WriteAllLines(SettingsPath, new[] { address, port.ToString(System.Globalization.CultureInfo.InvariantCulture) });
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				Log($"Could not save endpoint settings. {ex.Message}", true);
			}
		}

		private void Log(string message, bool warning)
		{
			string entry = $"[PS5Debug] {message}";
			Trace.WriteLine(entry);
			var currentHost = host;
			if (currentHost == null)
			{
				return;
			}

			var window = currentHost.MainWindow;
			var level = warning ? LogLevel.Warning : LogLevel.Information;
			if (window.IsHandleCreated && !window.IsDisposed)
			{
				try
				{
					window.BeginInvoke(new Action(() =>
					{
						if (host == currentHost)
						{
							currentHost.Logger.Log(level, entry);
						}
					}));
				}
				catch (InvalidOperationException)
				{
					// The window was closed while the message was queued.
				}
			}
		}

		public override void Terminate()
		{
			try
			{
#if TETZKAT_RECLASS
				if (host != null)
				{
					var functions = host.Process.CoreFunctions;
					if (ProviderActive)
					{
						host.Process.Close();
						host.Process.UpdateProcessInformations();
						functions.SetActiveFunctionsProvider(DefaultProvider);
					}
					// The fork's source exposes this method, but the v1.4.0.0 release DLL does not.
					var unregister = functions.GetType().GetMethod("UnregisterFunctions", new[] { typeof(string) });
					unregister?.Invoke(functions, new object[] { Provider });
				}
#endif
			}
			finally
			{
				session?.Dispose();
				menu?.Dispose();
				host = null;
			}
		}
	}
}
