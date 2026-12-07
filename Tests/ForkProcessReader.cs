#if TETZKAT_RECLASS
using System;
using System.Collections.Generic;
using System.IO;
using ReClassNET.Core;
using ReClassNET.Memory;
using ReClassNET.Util.Conversion;

namespace PS5Plugin.Tests
{
	// Exercises the released fork's address evaluator without starting WinForms.
	internal sealed class ForkProcessReader : IProcessReader
	{
		private readonly ICoreProcessFunctions native;
		private readonly IntPtr process;

		public ForkProcessReader(ICoreProcessFunctions native, IntPtr process)
		{
			this.native = native;
			this.process = process;
		}

		public EndianBitConverter BitConverter { get; set; } = EndianBitConverter.Little;

		public Module GetModuleByName(string name)
		{
			Module result = null;
			native.EnumerateRemoteSectionsAndModules(process, null, (ref EnumerateRemoteModuleData module) =>
			{
				if (string.Equals(Path.GetFileName(module.Path), name, StringComparison.OrdinalIgnoreCase))
				{
					result = new Module { Start = module.BaseAddress, Name = name };
				}
			});
			return result;
		}

		public byte[] ReadRemoteMemory(IntPtr address, int size)
		{
			var data = new byte[size];
			ReadRemoteMemoryIntoBuffer(address, ref data);
			return data;
		}

		public bool ReadRemoteMemoryIntoBuffer(IntPtr address, ref byte[] buffer)
		{
			return ReadRemoteMemoryIntoBuffer(address, ref buffer, 0, buffer.Length);
		}

		public bool ReadRemoteMemoryIntoBuffer(IntPtr address, ref byte[] buffer, int offset, int length)
		{
			return native.ReadRemoteMemory(process, address, ref buffer, offset, length);
		}

		public bool EnumerateRemoteSectionsAndModules(out List<Section> sections, out List<Module> modules) =>
			throw new NotSupportedException();

		public Section GetSectionToPointer(IntPtr address) => throw new NotSupportedException();
		public Module GetModuleToPointer(IntPtr address) => throw new NotSupportedException();
		public string ReadRemoteRuntimeTypeInformation(IntPtr address) => throw new NotSupportedException();
	}
}
#endif
