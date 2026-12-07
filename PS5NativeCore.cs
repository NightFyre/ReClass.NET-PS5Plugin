using System;
using ReClassNET.Core;
using ReClassNET.Debugger;
using ReClassNET.Memory;

namespace PS5Plugin
{
	internal sealed class PS5NativeCore : ICoreProcessFunctions
	{
		private readonly PS5Session session;
		private readonly Action<string, bool> log;

		public PS5NativeCore(PS5Session session, Action<string, bool> log)
		{
			this.session = session;
			this.log = log;
		}

		public void EnumerateProcesses(EnumerateProcessCallback callbackProcess)
		{
			if (callbackProcess == null)
			{
				return;
			}
			foreach (var process in session.ListProcesses())
			{
				var info = new EnumerateProcessData
				{
					Id = new IntPtr(process.Pid),
					Name = process.DisplayName,
					Path = $"PS5\\{process.Pid}\\{process.DisplayName}"
				};
				callbackProcess(ref info);
			}
		}

		public IntPtr OpenRemoteProcess(IntPtr pid, ProcessAccess desiredAccess) => session.Open(pid);
		public bool IsProcessValid(IntPtr process) => session.Validate(process);
		public void CloseRemoteProcess(IntPtr process) => session.Close(process);

		public void EnumerateRemoteSectionsAndModules(IntPtr process, EnumerateRemoteSectionCallback callbackSection,
			EnumerateRemoteModuleCallback callbackModule)
		{
			var map = session.GetMap(process, out var processName);
			if (map == null)
			{
				return;
			}
			if (callbackSection != null)
			{
				foreach (var region in map.Regions)
				{
					string image = RemoteMemoryMap.ModulePath(processName, region);
					bool executable = (region.Protection & MemoryRegion.Execute) != 0;
					var info = new EnumerateRemoteSectionData
					{
						BaseAddress = new IntPtr((long)region.Start),
						Size = new IntPtr((long)(region.End - region.Start)),
						Name = region.Name,
						ModulePath = image,
						Protection = TranslateProtection(region.Protection),
						Type = image.Length == 0 ? SectionType.Unknown : SectionType.Image,
						Category = image.Length == 0 ? SectionCategory.Unknown :
							executable ? SectionCategory.CODE : SectionCategory.DATA
					};
					callbackSection(ref info);
				}
			}
			if (callbackModule != null)
			{
				foreach (var module in map.Modules)
				{
					var info = new EnumerateRemoteModuleData
					{
						BaseAddress = new IntPtr((long)module.Start),
						Size = new IntPtr((long)(module.End - module.Start)),
						Path = module.Path
					};
					callbackModule(ref info);
				}
			}
		}

		private static SectionProtection TranslateProtection(ushort flags)
		{
			var protection = SectionProtection.NoAccess;
			if ((flags & MemoryRegion.Read) != 0)
			{
				protection |= SectionProtection.Read;
			}
			if ((flags & MemoryRegion.Write) != 0)
			{
				protection |= SectionProtection.Write;
			}
			if ((flags & MemoryRegion.Execute) != 0)
			{
				protection |= SectionProtection.Execute;
			}
			return protection;
		}

		public bool ReadRemoteMemory(IntPtr process, IntPtr address, ref byte[] buffer, int offset, int size)
		{
			return session.Read(process, unchecked((ulong)address.ToInt64()), buffer, offset, size);
		}

		public bool WriteRemoteMemory(IntPtr process, IntPtr address, ref byte[] buffer, int offset, int size)
		{
			return session.Write(process, unchecked((ulong)address.ToInt64()), buffer, offset, size);
		}

		public void ControlRemoteProcess(IntPtr process, ControlRemoteProcessAction action)
		{
			log("Process control is unavailable for PS5Debug memory sessions.", true);
		}

		public bool AttachDebuggerToProcess(IntPtr id)
		{
			log("Debugger events and breakpoints are unavailable for PS5Debug memory sessions.", true);
			return false;
		}

		public void DetachDebuggerFromProcess(IntPtr id) { }
		public bool AwaitDebugEvent(ref DebugEvent evt, int timeoutInMilliseconds) => false;
		public void HandleDebugEvent(ref DebugEvent evt) { }
		public bool SetHardwareBreakpoint(IntPtr id, IntPtr address, HardwareBreakpointRegister register,
			HardwareBreakpointTrigger trigger, HardwareBreakpointSize size, bool set) => false;

#if TETZKAT_RECLASS
		public int ConnectServer(string ip, short port)
		{
			// The fork's NetworkingForm treats 2 as connection failure.
			log("Use PS5Debug → Connect… to connect to a console.", true);
			return 2;
		}

		public bool OpenDumpFile(IntPtr dumpFilePath)
		{
			log("Disconnect from PS5Debug before opening a local dump.", true);
			return false;
		}
#endif
	}
}
