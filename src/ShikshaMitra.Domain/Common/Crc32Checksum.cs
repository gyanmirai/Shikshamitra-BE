using System;

namespace ShikshaMitra.Common;

public static class Crc32Checksum
{
	private static readonly uint[] Table = CreateTable();

	public static uint Compute(ReadOnlySpan<byte> data) => ~Append(uint.MaxValue, data);

	internal static uint Append(uint crc, ReadOnlySpan<byte> data)
	{
		foreach (var value in data) crc = Table[(crc ^ value) & 255] ^ (crc >> 8);
		return crc;
	}

	private static uint[] CreateTable()
	{
		var table = new uint[256];
		for (uint i = 0; i < table.Length; i++)
		{
			var value = i;
			for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xedb88320u ^ (value >> 1) : value >> 1;
			table[i] = value;
		}
		return table;
	}
}
