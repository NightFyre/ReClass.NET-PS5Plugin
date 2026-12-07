using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;

namespace PS5Plugin
{
	internal sealed class PS5Session : IDisposable
	{
		private readonly object sync = new object();
		private readonly Action<string, bool> log;
		private readonly Stopwatch clock = Stopwatch.StartNew();
		private PS5DebugClient client;
		private RemoteProcessEntry target;
		private IntPtr handle;
		private long nextHandle;
		private RemoteMemoryMap map;
		private long lastMap;
		private long lastCheck;
		private long lastReadError = -5000;
		private string lastError;
		private bool writes;
		private bool disposed;

		public PS5Session(Action<string, bool> log)
		{
			this.log = log;
		}

		public void UseConnection(PS5DebugClient connection, string endpoint)
		{
			lock (sync)
			{
				if (disposed)
				{
					throw new ObjectDisposedException(nameof(PS5Session));
				}
				Disconnect();
				client = connection;
				log($"Connected to {endpoint} (protocol {connection.Version}).", false);
			}
		}

		public bool Connected
		{
			get { lock (sync) { return client != null; } }
		}

		public bool WritesEnabled
		{
			get { lock (sync) { return writes; } }
		}

		public bool SetWrites(bool enabled)
		{
			lock (sync)
			{
				if (enabled && (target == null || !Validate(handle, true)))
				{
					return false;
				}
				writes = enabled;
				log(enabled ? $"Writes enabled for {target.Name} (PID {target.Pid})." : "Writes disabled.", false);
				return true;
			}
		}

		public RemoteProcessEntry[] ListProcesses()
		{
			lock (sync)
			{
				return Run("Process enumeration", Array.Empty<RemoteProcessEntry>(), client =>
				{
					var entries = client.ListProcesses().Where(p => p.Pid > 0).ToArray();
					if (entries.Length == 0)
					{
						log("PS5Debug returned no positive process IDs. Check the same endpoint in PS5 Debug Studio.", true);
					}
					return entries;
				});
			}
		}

		public string DescribeProcessList()
		{
			lock (sync)
			{
				if (client == null)
				{
					return lastError ?? "Disconnected. Use PS5Debug → Connect… first.";
				}
				return Run("Process enumeration", (string)null, connection =>
				{
					var entries = connection.ListProcesses();
					var usable = entries.Where(p => p.Pid > 0).ToArray();
					var examples = usable.OrderByDescending(p => string.Equals(p.Name, "eboot.bin",
							StringComparison.OrdinalIgnoreCase)).Take(8).Select(p => $"[{p.Pid}] {p.DisplayName}");
					int unnamed = usable.Count(p => string.IsNullOrWhiteSpace(p.Name));
					return $"Protocol {connection.Version} returned {entries.Length} process records. " +
					       $"{usable.Length} have a positive PID, including {unnamed} unnamed.\n\n" +
					       string.Join("\n", examples);
				}) ?? lastError;
			}
		}

		public IntPtr Open(IntPtr pid)
		{
			lock (sync)
			{
				Detach();
				return Run("Attach", IntPtr.Zero, client =>
				{
					var entry = client.ListProcesses().FirstOrDefault(p => p.Pid > 0 && p.Pid == pid.ToInt64());
					if (entry == null)
					{
						log($"PID {pid.ToInt64()} is no longer available.", true);
						return IntPtr.Zero;
					}
					var initialMap = new RemoteMemoryMap(entry.DisplayName, client.GetMaps(entry.Pid));
					if (initialMap.Regions.Length == 0)
					{
						log($"PID {entry.Pid} has no accessible user-space memory map.", true);
						return IntPtr.Zero;
					}
					handle = new IntPtr(0x5053350000000000L | ++nextHandle);
					target = entry;
					map = initialMap;
					lastMap = lastCheck = clock.ElapsedMilliseconds;
					log($"Attached to {entry.DisplayName} (PID {entry.Pid}, {map.Regions.Length} regions).", false);
					return handle;
				});
			}
		}

		public bool Validate(IntPtr process, bool immediate = false)
		{
			lock (sync)
			{
				if (!Matches(process))
				{
					return false;
				}
				if (!immediate && clock.ElapsedMilliseconds - lastCheck < 1000)
				{
					return true;
				}
				if (Run("Process validation", false, client => client.ListProcesses(false).Any(p =>
					p.Pid == target.Pid && string.Equals(p.Name, target.Name, StringComparison.Ordinal))))
				{
					lastCheck = clock.ElapsedMilliseconds;
					return true;
				}
				if (target != null)
				{
					log($"PID {target.Pid} could not be validated. Select the process again to attach.", true);
					Detach();
				}
				return false;
			}
		}

		public void Close(IntPtr process)
		{
			lock (sync)
			{
				if (Matches(process))
				{
					Detach();
				}
			}
		}

		public RemoteMemoryMap GetMap(IntPtr process, out string processName)
		{
			lock (sync)
			{
				processName = string.Empty;
				if (!Validate(process) || !RefreshMap(false))
				{
					return null;
				}
				processName = target.DisplayName;
				return map;
			}
		}

		public bool Read(IntPtr process, ulong address, byte[] buffer, int offset, int size)
		{
			if (!ValidBuffer(buffer, offset, size))
			{
				return false;
			}
			lock (sync)
			{
				bool success = Validate(process) &&
					(map.Contains(address, size, false) ||
					 (clock.ElapsedMilliseconds - lastMap >= 1000 && RefreshMap(true) &&
					  map.Contains(address, size, false))) &&
					(size == 0 || Run("Read", false, client =>
					{
						client.Read(target.Pid, address, buffer, offset, size);
						return true;
					}, true));
				if (!success)
				{
					Array.Clear(buffer, offset, size);
				}
				return success;
			}
		}

		public bool Write(IntPtr process, ulong address, byte[] buffer, int offset, int size)
		{
			lock (sync)
			{
				if (!writes || !Matches(process) || !ValidBuffer(buffer, offset, size))
				{
					return false;
				}
				if (!Validate(process, true) || !RefreshMap(true))
				{
					writes = false;
					return false;
				}
				if (!map.Contains(address, size, true))
				{
					log($"Write refused at 0x{address:X}: the full range must be mapped and writable.", true);
					return false;
				}
				if (size == 0)
				{
					return true;
				}
				bool success = Run($"Write at 0x{address:X}", false, client =>
				{
					client.Write(target.Pid, address, buffer, offset, size);
					return true;
				});
				if (!success)
				{
					writes = false;
					log("Writes disabled after a failed write. Reload the address to check its contents.", true);
				}
				return success;
			}
		}

		private bool RefreshMap(bool force)
		{
			if (!force && clock.ElapsedMilliseconds - lastMap < 1000)
			{
				return true;
			}
			lastMap = clock.ElapsedMilliseconds;
			var updated = Run<RemoteMemoryMap>("Memory map", null,
				client => new RemoteMemoryMap(target.DisplayName, client.GetMaps(target.Pid)));
			if (updated == null || updated.Regions.Length == 0)
			{
				if (target != null)
				{
					Detach();
				}
				return false;
			}
			if (map.ImageBase.HasValue && map.ImageBase != updated.ImageBase)
			{
				log("The main image changed. Select the process again to refresh its addresses.", true);
				Detach();
				return false;
			}
			map = updated;
			return true;
		}

		private static bool ValidBuffer(byte[] buffer, int offset, int size)
		{
			return buffer != null && offset >= 0 && size >= 0 && offset <= buffer.Length - size;
		}

		private bool Matches(IntPtr process)
		{
			return client != null && target != null && handle == process;
		}

		private T Run<T>(string operation, T fallback, Func<PS5DebugClient, T> action, bool throttle = false)
		{
			if (client == null)
			{
				return fallback;
			}
			try
			{
				return action(client);
			}
			catch (PS5CommandException ex)
			{
				lastError = $"{operation} failed. {ex.Message}";
				if (!throttle || clock.ElapsedMilliseconds - lastReadError >= 5000)
				{
					lastReadError = clock.ElapsedMilliseconds;
					log(lastError, true);
				}
			}
			catch (Exception ex) when (ex is IOException || ex is SocketException || ex is InvalidDataException)
			{
				Disconnect();
				lastError = $"{operation} lost the PS5Debug connection. {ex.Message} Reconnect and reattach.";
				log(lastError, true);
			}
			return fallback;
		}

		private void Detach()
		{
			var previous = target;
			target = null;
			map = null;
			handle = IntPtr.Zero;
			writes = false;
			if (previous != null)
			{
				log($"Detached from PID {previous.Pid}.", false);
			}
		}

		public void Disconnect()
		{
			lock (sync)
			{
				Detach();
				client?.Dispose();
				client = null;
				lastError = null;
			}
		}

		public void Dispose()
		{
			lock (sync)
			{
				disposed = true;
				Disconnect();
			}
		}
	}
}
