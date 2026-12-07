using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace PS5Plugin
{
	internal sealed class RemoteProcessEntry
	{
		public RemoteProcessEntry(int pid, string name)
		{
			Pid = pid;
			Name = name;
		}

		public int Pid { get; }
		public string Name { get; }
		public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"PID {Pid} (unnamed)" : Name;
	}

	internal sealed class MemoryRegion
	{
		public const ushort Read = 1;
		public const ushort Write = 2;
		public const ushort Execute = 4;

		public MemoryRegion(string name, ulong start, ulong end, ulong offset, ushort protection)
		{
			Name = name;
			Start = start;
			End = end;
			Offset = offset;
			Protection = protection;
		}

		public string Name { get; }
		public ulong Start { get; }
		public ulong End { get; }
		public ulong Offset { get; }
		public ushort Protection { get; }
	}

	internal sealed class PS5CommandException : IOException
	{
		public PS5CommandException(uint status)
			: base($"PS5Debug returned status 0x{status:X8}.")
		{
		}
	}

	// The command socket carries one complete request/reply at a time. All numeric
	// fields use little-endian encoding. See upstream protocol references in README.
	internal sealed class PS5DebugClient : IDisposable
	{
		private const uint Magic = 0xFFAABBCC;
		private const uint VersionCommand = 0xBD000001;
		private const uint ListCommand = 0xBDAA0001;
		private const uint ReadCommand = 0xBDAA0002;
		private const uint WriteCommand = 0xBDAA0003;
		private const uint MapsCommand = 0xBDAA0004;
		private const uint Success = 0x80000000;
		private const int ProcessRecordSize = 36;
		private const int MapRecordSize = 58;
		private const int IoChunkSize = 0x10000;

		private readonly object sync = new object();
		private readonly TcpClient socket;
		private readonly NetworkStream stream;
		private readonly Stopwatch transaction = new Stopwatch();
		private readonly byte[] request = new byte[28];
		private readonly byte[] word = new byte[4];
		private readonly int timeout;
		private int transactionLimit;
		private bool disposed;

		private PS5DebugClient(TcpClient socket, int timeout)
		{
			this.socket = socket;
			this.timeout = timeout;
			stream = socket.GetStream();
		}

		public string Version { get; private set; }

		public static PS5DebugClient Connect(string host, int port, int timeout = 1800, int connectTimeout = 6000)
		{
			var tcp = new TcpClient { NoDelay = true };
			try
			{
				var operation = tcp.BeginConnect(host, port, null, null);
				using (var completed = operation.AsyncWaitHandle)
				{
					if (!completed.WaitOne(connectTimeout))
					{
						throw new IOException("Timed out connecting to PS5Debug.");
					}
					tcp.EndConnect(operation);
				}
				var client = new PS5DebugClient(tcp, timeout);
				client.Version = client.Exchange(() =>
				{
					client.Send(VersionCommand, 0);
					var bytes = client.Receive(client.ReadCount(64));
					var version = Encoding.ASCII.GetString(bytes).TrimEnd('\0');
					if (!System.Version.TryParse(version, out _))
					{
						throw new InvalidDataException("The endpoint returned an invalid PS5Debug protocol version.");
					}
					return version;
				}, connectTimeout);
				return client;
			}
			catch
			{
				tcp.Dispose();
				throw;
			}
		}

		public RemoteProcessEntry[] ListProcesses(bool discovery = true)
		{
			return Exchange(() =>
			{
				Send(ListCommand, 0);
				ExpectSuccess();
				var entries = new RemoteProcessEntry[ReadCount(4096)];
				var data = Receive(entries.Length * ProcessRecordSize);
				for (int i = 0, offset = 0; i < entries.Length; i++, offset += ProcessRecordSize)
				{
					entries[i] = new RemoteProcessEntry(BitConverter.ToInt32(data, offset + 32), ReadName(data, offset));
				}
				return entries;
			}, discovery ? 6000 : 0);
		}

		public MemoryRegion[] GetMaps(int pid)
		{
			return Exchange(() =>
			{
				Put(12, (uint)pid);
				Send(MapsCommand, 4);
				ExpectSuccess();
				var entries = new MemoryRegion[ReadCount(65536)];
				var data = Receive(entries.Length * MapRecordSize);
				for (int i = 0, offset = 0; i < entries.Length; i++, offset += MapRecordSize)
				{
					entries[i] = new MemoryRegion(ReadName(data, offset),
						BitConverter.ToUInt64(data, offset + 32), BitConverter.ToUInt64(data, offset + 40),
						BitConverter.ToUInt64(data, offset + 48), BitConverter.ToUInt16(data, offset + 56));
				}
				return entries;
			});
		}

		public void Read(int pid, ulong address, byte[] buffer, int offset, int size)
		{
			Exchange(() =>
			{
				SendMemoryRequest(ReadCommand, pid, address, size);
				ExpectSuccess();
				ReceiveInto(buffer, offset, size);
				return true;
			});
		}

		public void Write(int pid, ulong address, byte[] buffer, int offset, int size)
		{
			Exchange(() =>
			{
				SendMemoryRequest(WriteCommand, pid, address, size);
				ExpectSuccess();
				while (size > 0)
				{
					int chunk = Math.Min(size, IoChunkSize);
					stream.WriteTimeout = TimeRemaining();
					stream.Write(buffer, offset, chunk);
					offset += chunk;
					size -= chunk;
				}
				ExpectSuccess();
				return true;
			});
		}

		private T Exchange<T>(Func<T> action, int timeLimit = 0)
		{
			lock (sync)
			{
				if (disposed)
				{
					throw new IOException("The PS5Debug command socket is closed.");
				}
				transactionLimit = timeLimit == 0 ? timeout : timeLimit;
				transaction.Restart();
				try
				{
					return action();
				}
				catch (PS5CommandException)
				{
					// The status word ends this response. Other commands can still run.
					throw;
				}
				catch (Exception ex) when (ex is IOException || ex is SocketException || ex is InvalidDataException)
				{
					// Framing is no longer trustworthy after a timeout, EOF or malformed reply.
					Dispose();
					throw;
				}
			}
		}

		private void SendMemoryRequest(uint command, int pid, ulong address, int size)
		{
			Put(12, (uint)pid);
			Put(16, (uint)address);
			Put(20, (uint)(address >> 32));
			Put(24, (uint)size);
			Send(command, 16);
		}

		private void Send(uint command, int bodySize)
		{
			Put(0, Magic);
			Put(4, command);
			Put(8, (uint)bodySize);
			stream.WriteTimeout = TimeRemaining();
			stream.Write(request, 0, 12 + bodySize);
		}

		private void Put(int offset, uint value)
		{
			request[offset] = (byte)value;
			request[offset + 1] = (byte)(value >> 8);
			request[offset + 2] = (byte)(value >> 16);
			request[offset + 3] = (byte)(value >> 24);
		}

		private int TimeRemaining()
		{
			int remaining = transactionLimit - (int)transaction.ElapsedMilliseconds;
			if (remaining <= 0)
			{
				throw new IOException("The PS5Debug command timed out.");
			}
			return remaining;
		}

		private void ExpectSuccess()
		{
			uint status = ReceiveWord();
			if (status == Success)
			{
				return;
			}
			if ((status & 0xF0000000) == 0xF0000000)
			{
				throw new PS5CommandException(status);
			}
			throw new InvalidDataException($"Unexpected PS5Debug status 0x{status:X8}.");
		}

		private int ReadCount(int limit)
		{
			uint count = ReceiveWord();
			if (count > limit)
			{
				throw new InvalidDataException($"The PS5Debug reply count {count} exceeds {limit}.");
			}
			return (int)count;
		}

		private uint ReceiveWord()
		{
			ReceiveInto(word, 0, word.Length);
			return BitConverter.ToUInt32(word, 0);
		}

		private byte[] Receive(int size)
		{
			var data = new byte[size];
			ReceiveInto(data, 0, size);
			return data;
		}

		private void ReceiveInto(byte[] buffer, int offset, int size)
		{
			while (size > 0)
			{
				stream.ReadTimeout = TimeRemaining();
				int read = stream.Read(buffer, offset, size);
				if (read == 0)
				{
					throw new EndOfStreamException("PS5Debug closed the command connection.");
				}
				offset += read;
				size -= read;
			}
		}

		private static string ReadName(byte[] data, int offset)
		{
			int nul = Array.IndexOf(data, (byte)0, offset, 32);
			return Encoding.UTF8.GetString(data, offset, nul < 0 ? 32 : nul - offset);
		}

		public void Dispose()
		{
			lock (sync)
			{
				if (!disposed)
				{
					disposed = true;
					socket.Dispose();
				}
			}
		}
	}
}
