using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PS5Plugin
{
	internal sealed class RemoteModule
	{
		public RemoteModule(string path, ulong start, ulong end)
		{
			Path = path;
			Start = start;
			End = end;
		}

		public string Path { get; }
		public ulong Start { get; }
		public ulong End { get; }
	}

	internal sealed class RemoteMemoryMap
	{
		private static readonly string[] ImageExtensions = { ".elf", ".bin", ".self", ".prx", ".sprx", ".so" };
		private readonly List<Tuple<ulong, ulong>> readable;
		private readonly List<Tuple<ulong, ulong>> writable;

		public RemoteMemoryMap(string processName, MemoryRegion[] regions)
		{
			Regions = regions.Where(r => r.End > r.Start && r.End <= 0x0000800000000000UL)
				.OrderBy(r => r.Start).ToArray();
			readable = BuildRanges(MemoryRegion.Read);
			writable = BuildRanges(MemoryRegion.Write);
			Modules = Regions.Select(r => new { Path = ModulePath(processName, r), Region = r })
				.Where(r => r.Path.Length != 0)
				.GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
				.Select(g => new RemoteModule(g.Key, g.Min(r => r.Region.Start), g.Max(r => r.Region.End)))
				.OrderBy(m => m.Start).ToArray();
			ImageBase = Modules.FirstOrDefault(module =>
				FileName(module.Path).Equals(processName, StringComparison.OrdinalIgnoreCase))?.Start;
		}

		public MemoryRegion[] Regions { get; }
		public RemoteModule[] Modules { get; }
		public ulong? ImageBase { get; }

		public static string ModulePath(string processName, MemoryRegion region)
		{
			string path = region.Name.Trim();
			if (path.Equals("executable", StringComparison.OrdinalIgnoreCase) ||
			    path.Equals("eboot", StringComparison.OrdinalIgnoreCase))
			{
				return path.Equals("eboot", StringComparison.OrdinalIgnoreCase) ? "eboot.bin" : processName;
			}

			string fileName = FileName(path);
			if (fileName.Equals(processName, StringComparison.OrdinalIgnoreCase))
			{
				return processName;
			}
			return fileName.Length != 0 &&
				ImageExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase) ? path : string.Empty;
		}

		private static string FileName(string path)
		{
			return path.Substring(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1);
		}

		private List<Tuple<ulong, ulong>> BuildRanges(ushort permission)
		{
			var ranges = new List<Tuple<ulong, ulong>>();
			foreach (var region in Regions.Where(r => (r.Protection & permission) != 0))
			{
				int last = ranges.Count - 1;
				if (last >= 0 && region.Start <= ranges[last].Item2)
				{
					if (region.End > ranges[last].Item2)
					{
						ranges[last] = Tuple.Create(ranges[last].Item1, region.End);
					}
				}
				else
				{
					ranges.Add(Tuple.Create(region.Start, region.End));
				}
			}
			return ranges;
		}

		public bool Contains(ulong address, int size, bool write)
		{
			if (size < 0 || (ulong)size > ulong.MaxValue - address)
			{
				return false;
			}
			if (size == 0)
			{
				return true;
			}

			var ranges = write ? writable : readable;
			int low = 0;
			int high = ranges.Count - 1;
			while (low <= high)
			{
				int middle = low + (high - low) / 2;
				var range = ranges[middle];
				if (address < range.Item1)
				{
					high = middle - 1;
				}
				else if (address >= range.Item2)
				{
					low = middle + 1;
				}
				else
				{
					return address + (ulong)size <= range.Item2;
				}
			}
			return false;
		}
	}
}
