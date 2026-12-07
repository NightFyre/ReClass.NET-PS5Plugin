using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using ReClassNET.Core;
using ReClassNET.Memory;

namespace PS5Plugin.Tests
{
	internal static class Program
	{
		private static int Main(string[] args)
		{
			var tests = new Action[] { NativeAdapterAndPointerTraversal, UnnamedProcessesRemainSelectable, WritesRequireOptIn, RemoteFailures,
				ProcessRestart, ConnectionLoss, TimeoutClosesConnection, MalformedReply, ConcurrentReads };
			try
			{
				foreach (var test in tests)
				{
					test();
					Console.WriteLine($"PASS {test.Method.Name}");
				}
#if TETZKAT_RECLASS
				ForkAddressExpressions();
				Console.WriteLine("PASS Tetzkat module expressions and pointer chains");
#endif
				if (args.Length > 0)
				{
					var version = FileVersionInfo.GetVersionInfo(args[0]);
					Require(version.ProductName == "ReClass.NET Plugin", "Loader product metadata");
					Console.WriteLine("PASS Loader product metadata");
#if PS5_HOST_INTEGRATION
					var plugin = System.Reflection.Assembly.LoadFrom(args[0]).GetType("PS5Plugin.PS5PluginExt", true);
					Require(typeof(ReClassNET.Plugins.Plugin).IsAssignableFrom(plugin), "Loader entry point in the built DLL");
					Console.WriteLine("PASS Loader entry point");
#endif
				}
#if PS5_HOST_INTEGRATION
				ReClassHostExpressions();
				Console.WriteLine("PASS ReClass.NET host address expressions");
#endif
				return 0;
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine(ex);
				return 1;
			}
		}

#if TETZKAT_RECLASS
		private static void ForkAddressExpressions()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock);
			ICoreProcessFunctions native = Adapter(session);
			var handle = native.OpenRemoteProcess(new IntPtr(mock.Pid), ProcessAccess.Read);
			var reader = new ForkProcessReader(native, handle);
			var moduleAddress = ReClassNET.AddressParser.Parser.Parse("<eboot.bin> + 0x20");
			var chain = ReClassNET.AddressParser.Parser.Parse("[[<eboot.bin> + 0x20] + 0x18] + 0x28");
			Require(ReClassNET.AddressParser.DynamicCompiler.CompileExpression(moduleAddress)(reader) == Ptr(MockPS5Debug.ImageBase + 0x20),
				"Fork resolves the module-relative expression");
			Require(ReClassNET.AddressParser.DynamicCompiler.CompileExpression(chain)(reader) == Ptr(MockPS5Debug.Heap + 0x128),
				"Fork reads two native 64-bit pointers");
			Require(native.ConnectServer("127.0.0.1", 744) == 2 && !native.OpenDumpFile(IntPtr.Zero) &&
				native.IsProcessValid(handle), "Fork-only commands leave the memory attachment intact");
		}
#endif

		private static void UnnamedProcessesRemainSelectable()
		{
			using var mock = new MockPS5Debug { ProcessName = string.Empty };
			using var session = Connect(mock);
			var native = Adapter(session);
			var process = new EnumerateProcessData();
			native.EnumerateProcesses((ref EnumerateProcessData entry) => process = entry);
			Require(process.Id.ToInt64() == mock.Pid && process.Name == $"PID {mock.Pid} (unnamed)",
				"Keep records that have a valid PID but no name");
			Require(session.DescribeProcessList().Contains("including 1 unnamed"), "Diagnose missing payload names");
			Require(native.OpenRemoteProcess(process.Id, ProcessAccess.Full) != IntPtr.Zero, "Attach by the unnamed process's PID");
			mock.Pid = 0;
			Require(session.DescribeProcessList().Contains("returned 0 process records"), "Distinguish empty payload replies");
		}

		private static PS5Session Connect(MockPS5Debug mock, int timeout = 1800)
		{
			var session = new PS5Session((_, __) => { });
			session.UseConnection(PS5DebugClient.Connect("127.0.0.1", mock.Port, timeout), "mock");
			return session;
		}

		private static PS5NativeCore Adapter(PS5Session session) => new PS5NativeCore(session, (_, __) => { });
		private static IntPtr Ptr(ulong address) => new IntPtr((long)address);

		private static void NativeAdapterAndPointerTraversal()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock);
			var native = Adapter(session);
			var process = new EnumerateProcessData();
			native.EnumerateProcesses((ref EnumerateProcessData entry) => process = entry);
			Require(process.Name == "eboot.bin" && process.Id.ToInt64() == mock.Pid, "Process record");
			var handle = native.OpenRemoteProcess(process.Id, ProcessAccess.Full);
			Require(handle != IntPtr.Zero && native.IsProcessValid(handle), "Attach");

			var sections = new List<EnumerateRemoteSectionData>();
			var modules = new List<EnumerateRemoteModuleData>();
			native.EnumerateRemoteSectionsAndModules(handle,
				(ref EnumerateRemoteSectionData section) => sections.Add(section),
				(ref EnumerateRemoteModuleData module) => modules.Add(module));
			Require(sections.Count == 5 && sections[0].Protection == (SectionProtection.Read | SectionProtection.Execute),
				"64-bit regions and PS5-to-ReClass protection translation");
			Require(sections[3].Protection == SectionProtection.NoAccess, "Guard mapped without access");
			Require(modules.Count == 2 && modules[0].Path == "eboot.bin" && modules[0].Size.ToInt64() == 0x2000 &&
				modules[0].BaseAddress == Ptr(MockPS5Debug.ImageBase), "Module grouping and eboot alias");

			var pointer = new byte[12];
			pointer[0] = 0xA5;
			Require(native.ReadRemoteMemory(handle, modules[0].BaseAddress + 0x20, ref pointer, 2, 8), "Module-relative read");
			Require(pointer[0] == 0xA5 && BitConverter.ToUInt64(pointer, 2) == MockPS5Debug.Heap, "x64 pointer and buffer offset");
			Require(native.ReadRemoteMemory(handle, Ptr(BitConverter.ToUInt64(pointer, 2)) + 0x18, ref pointer, 2, 8), "Second pointer");
			var bytes = new byte[4];
			Require(native.ReadRemoteMemory(handle, Ptr(BitConverter.ToUInt64(pointer, 2)) + 0x28, ref bytes, 0, 4) &&
				BitConverter.ToInt32(bytes, 0) == 0x12345678, "Final value");

			int reads = mock.Reads;
			Require(!native.ReadRemoteMemory(handle, Ptr(MockPS5Debug.Heap + 0xFFF), ref bytes, 0, 4) &&
				bytes.All(b => b == 0) && mock.Reads == reads, "Crossing an inaccessible page fails and clears the buffer");
			Require(!session.Read(handle, ulong.MaxValue - 1, bytes, 0, 4), "Reject overflowing ranges");
			Require(!session.Read(handle, MockPS5Debug.Heap, bytes, 3, 4), "Reject invalid buffer slices");
			native.CloseRemoteProcess(handle);
			Require(!native.IsProcessValid(handle) && mock.Reads == reads, "Detach invalidates the handle");
		}

		private static void WritesRequireOptIn()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock);
			var native = Adapter(session);
			var pid = new IntPtr(mock.Pid);
			var handle = native.OpenRemoteProcess(pid, ProcessAccess.Full);
			var bytes = new byte[] { 0xAA, 0x11, 0x22, 0xBB };
			IntPtr address = Ptr(MockPS5Debug.Heap + 0x128);
			Require(!native.WriteRemoteMemory(handle, address, ref bytes, 1, 2) && mock.Writes == 0,
				"Writes are disabled by default");
			Require(session.SetWrites(true), "Opt-in");
			Require(!native.WriteRemoteMemory(handle, Ptr(MockPS5Debug.ImageBase), ref bytes, 0, 4) && mock.Writes == 0,
				"Read-only regions cannot be written");
			Require(native.WriteRemoteMemory(handle, address, ref bytes, 1, 2) && mock.Writes == 1, "Write acknowledged");
			Require(native.ReadRemoteMemory(handle, address, ref bytes, 0, 4) &&
				bytes.SequenceEqual(new byte[] { 0x11, 0x22, 0x34, 0x12 }), "Read back the exact write slice");
			mock.RejectNextWrite = true;
			Require(!native.WriteRemoteMemory(handle, address, ref bytes, 0, 4) && !session.WritesEnabled && mock.Writes == 2,
				"Final write rejection closes the write gate");
			Require(session.SetWrites(true), "Reenable after rejection");
			native.CloseRemoteProcess(handle);
			var next = native.OpenRemoteProcess(pid, ProcessAccess.Full);
			Require(next != handle && !session.WritesEnabled &&
				!native.WriteRemoteMemory(next, address, ref bytes, 0, 4), "Reattach resets opt-in");
		}

		private static void RemoteFailures()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock);
			var handle = session.Open(new IntPtr(mock.Pid));
			var bytes = new byte[] { 1, 2, 3, 4 };
			mock.RejectNextRead = true;
			Require(!session.Read(handle, MockPS5Debug.Heap, bytes, 1, 2) &&
				bytes.SequenceEqual(new byte[] { 1, 0, 0, 4 }), "Read error clears exactly the requested slice");
			Require(session.Connected && session.Read(handle, MockPS5Debug.Heap, bytes, 0, 4),
				"Status rejection preserves framing");
		}

		private static void ProcessRestart()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock);
			var handle = session.Open(new IntPtr(mock.Pid));
			Require(session.SetWrites(true), "Initial write permission");
			mock.Pid = 0;
			Require(!session.Validate(handle, true) && !session.WritesEnabled && session.Connected, "PID disappearance detaches");
			mock.Pid = 174;
			mock.Rebase = true;
			var nextHandle = session.Open(new IntPtr(mock.Pid));
			Require(nextHandle != IntPtr.Zero && nextHandle != handle, "Restart requires a new handle");
			Require(session.GetMap(nextHandle, out _).Modules[0].Start == MockPS5Debug.ImageBase + 0x40000,
				"New attachment uses the current ASLR layout");
			Require(session.SetWrites(true), "Opt-in to the new process");
			mock.Rebase = false;
			Require(!session.Write(nextHandle, MockPS5Debug.Heap, new byte[4], 0, 4) && !session.WritesEnabled &&
				!session.Validate(nextHandle) && mock.Writes == 0, "Image change invalidates the attachment before a write");
		}

		private static void ConnectionLoss()
		{
			using var mock = new MockPS5Debug();
			using var replacement = new MockPS5Debug();
			using var session = Connect(mock);
			var handle = session.Open(new IntPtr(mock.Pid));
			Require(session.SetWrites(true), "Opt-in before disconnect");
			mock.DropNextRead = true;
			var bytes = new byte[] { 1, 2, 3, 4 };
			Require(!session.Read(handle, MockPS5Debug.Heap + 0x128, bytes, 0, 4) && bytes.All(b => b == 0) &&
				!session.Connected && !session.WritesEnabled, "EOF mid-read clears the buffer and invalidates the connection");
			session.UseConnection(PS5DebugClient.Connect("127.0.0.1", replacement.Port), "replacement");
			Require(!session.Validate(handle) && session.Open(new IntPtr(replacement.Pid)) != handle,
				"Reconnect doesn't restore stale handles");
		}

		private static void TimeoutClosesConnection()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock, 400);
			var handle = session.Open(new IntPtr(mock.Pid));
			mock.StallNextRead = true;
			Require(!session.Read(handle, MockPS5Debug.Heap, new byte[4], 0, 4) && !session.Connected,
				"An incomplete reply times out");
		}

		private static void MalformedReply()
		{
			using var mock = new MockPS5Debug { OversizedMap = true };
			using var session = Connect(mock);
			Require(session.Open(new IntPtr(mock.Pid)) == IntPtr.Zero && !session.Connected,
				"An invalid count closes the connection before allocating the records");
		}

		private static void ConcurrentReads()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock);
			var handle = session.Open(new IntPtr(mock.Pid));
			Parallel.For(0, 24, i =>
			{
				bool pointer = i % 2 == 0;
				var bytes = new byte[pointer ? 8 : 4];
				Require(session.Read(handle, pointer ? MockPS5Debug.ImageBase + 0x20 : MockPS5Debug.Heap + 0x128,
					bytes, 0, bytes.Length), "Parallel read");
				Require(pointer ? BitConverter.ToUInt64(bytes, 0) == MockPS5Debug.Heap :
					BitConverter.ToInt32(bytes, 0) == 0x12345678, "Replies reach the corresponding callers");
			});
			Require(mock.Reads == 24, "All concurrent requests were served");
		}

#if PS5_HOST_INTEGRATION
		private static void ReClassHostExpressions()
		{
			using var mock = new MockPS5Debug();
			using var session = Connect(mock);
			using var manager = new CoreFunctionsManager();
			manager.RegisterFunctions("Mock PS5Debug", Adapter(session));
			manager.SetActiveFunctionsProvider("Mock PS5Debug");
			using var process = new RemoteProcess(manager);
			process.Open(manager.EnumerateProcesses().Single());
			process.UpdateProcessInformations();
			Require(process.ParseAddress("<eboot.bin> + 20") == Ptr(MockPS5Debug.ImageBase + 0x20), "Native formula module lookup");
			Require(process.ParseAddress("[[<eboot.bin> + 20] + 18] + 28") == Ptr(MockPS5Debug.Heap + 0x128),
				"Native formula x64 nested dereference");
		}
#endif

		private static void Require(bool result, string scenario)
		{
			if (!result)
			{
				throw new InvalidOperationException(scenario);
			}
		}
	}
}
