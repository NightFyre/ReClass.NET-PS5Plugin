using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace PS5Plugin.Tests
{
	internal sealed class MockPS5Debug : IDisposable
	{
		public const ulong ImageBase = 0x0000000920000000;
		public const ulong Heap = 0x0000000A30001000;
		public const ulong Library = 0x0000000B10000000;
		private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
		private readonly Dictionary<ulong, byte> data = new Dictionary<ulong, byte>();
		private readonly Task server;
		private TcpClient connection;

		public MockPS5Debug()
		{
			Put(ImageBase + 0x20, BitConverter.GetBytes(Heap));
			Put(Heap + 0x18, BitConverter.GetBytes(Heap + 0x100));
			Put(Heap + 0x128, BitConverter.GetBytes(0x12345678));
			listener.Start();
			server = Task.Run(Serve);
		}

		public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
		public volatile int Pid = 135;
		public string ProcessName = "eboot.bin";
		public volatile int Reads;
		public volatile int Writes;
		public volatile bool Rebase;
		public volatile bool RejectNextRead;
		public volatile bool RejectNextWrite;
		public volatile bool DropNextRead;
		public volatile bool OversizedMap;
		public volatile bool StallNextRead;

		private void Serve()
		{
			using (connection = listener.AcceptTcpClient())
			{
				connection.NoDelay = true;
				using (var stream = connection.GetStream())
				using (var reader = new BinaryReader(stream))
				{
					while (true)
					{
						int first = stream.ReadByte();
						if (first == -1)
						{
							return;
						}
						if (first != 0xCC || reader.ReadByte() != 0xBB || reader.ReadUInt16() != 0xFFAA)
						{
							throw new InvalidDataException("Bad request magic.");
						}
						uint command = reader.ReadUInt32();
						uint length = reader.ReadUInt32();
						int pid = Pid;
						switch (command)
						{
							case 0xBD000001:
								Require(length == 0);
								Send(stream, BitConverter.GetBytes(3));
								Send(stream, Encoding.ASCII.GetBytes("1.3"));
								break;
							case 0xBDAA0001:
								Require(length == 0);
								Status(stream);
								Send(stream, BitConverter.GetBytes(pid == 0 ? 0 : 1));
								if (pid != 0)
								{
									Send(stream, Name(ProcessName));
									Send(stream, BitConverter.GetBytes(pid));
								}
								break;
							case 0xBDAA0004:
								Require(length == 4 && reader.ReadInt32() == pid);
								Status(stream);
								if (OversizedMap)
								{
									Send(stream, BitConverter.GetBytes(uint.MaxValue));
									break;
								}
								Maps(stream, Rebase ? ImageBase + 0x40000 : ImageBase);
								break;
							case 0xBDAA0002:
							case 0xBDAA0003:
								Require(length == 16 && reader.ReadInt32() == pid);
								ulong address = reader.ReadUInt64();
								int size = reader.ReadInt32();
								Require(size > 0 && size < 0x100000);
								if (command == 0xBDAA0002)
								{
									Reads++;
									if (RejectNextRead)
									{
										RejectNextRead = false;
										Status(stream, 0xF0000001);
										break;
									}
									Status(stream);
									if (StallNextRead)
									{
										StallNextRead = false;
										System.Threading.Thread.Sleep(700);
										return;
									}
									var result = new byte[size];
									for (int i = 0; i < size; i++)
									{
										data.TryGetValue(address + (ulong)i, out result[i]);
									}
									if (DropNextRead)
									{
										DropNextRead = false;
										stream.Write(result, 0, Math.Min(result.Length, 2));
										return;
									}
									Send(stream, result);
								}
								else
								{
									Writes++;
									Status(stream);
									var bytes = reader.ReadBytes(size);
									Require(bytes.Length == size);
									if (RejectNextWrite)
									{
										RejectNextWrite = false;
										Status(stream, 0xF0000001);
									}
									else
									{
										Put(address, bytes);
										Status(stream);
									}
								}
								break;
							default:
								throw new InvalidDataException($"Unexpected command 0x{command:X8}.");
						}
					}
				}
			}
		}

		private static void Maps(Stream stream, ulong image)
		{
			Send(stream, BitConverter.GetBytes(5));
			Region(stream, "executable", image, image + 0x1000, 0, 5);
			Region(stream, "/app0/eboot.bin", image + 0x1000, image + 0x2000, 0x1000, 3);
			Region(stream, "", Heap, Heap + 0x1000, 0, 3);
			Region(stream, "guard", Heap + 0x1000, Heap + 0x2000, 0, 0);
			Region(stream, "test.sprx", Library, Library + 0x1000, 0, 5);
		}

		private static void Region(Stream stream, string name, ulong start, ulong end, ulong offset, ushort protection)
		{
			Send(stream, Name(name));
			Send(stream, BitConverter.GetBytes(start));
			Send(stream, BitConverter.GetBytes(end));
			Send(stream, BitConverter.GetBytes(offset));
			Send(stream, BitConverter.GetBytes(protection));
		}

		private static void Status(Stream stream, uint code = 0x80000000)
		{
			Send(stream, BitConverter.GetBytes(code));
		}

		private static byte[] Name(string name)
		{
			var buffer = new byte[32];
			Encoding.UTF8.GetBytes(name).CopyTo(buffer, 0);
			return buffer;
		}

		private static void Send(Stream stream, byte[] bytes)
		{
			// Fragment every field so clients cannot assume TCP packet boundaries.
			for (int offset = 0; offset < bytes.Length; offset += 3)
			{
				stream.Write(bytes, offset, Math.Min(3, bytes.Length - offset));
			}
		}

		private void Put(ulong address, byte[] bytes)
		{
			for (int i = 0; i < bytes.Length; i++)
			{
				data[address + (ulong)i] = bytes[i];
			}
		}

		private static void Require(bool condition)
		{
			if (!condition)
			{
				throw new InvalidDataException("Incorrect request layout or payload.");
			}
		}

		public void Dispose()
		{
			listener.Stop();
			if (!server.IsCompleted && !server.Wait(2000))
			{
				connection?.Close();
				throw new TimeoutException("Mock connection did not close.");
			}
			server.GetAwaiter().GetResult();
		}
	}
}
