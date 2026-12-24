using System;
using System.Globalization;
using System.IO;
using Microsoft.AspNetCore.DataProtection;

namespace ShikshaMitra.HR.Reports;

// Scratch data belongs to one operation. The in-memory key is never persisted.
// Bind each protected block to its offset so swapped blocks fail the export.
internal sealed class HrReportScratch : IDisposable
{
	internal readonly record struct Block(long Offset, int Length);
	private readonly EphemeralDataProtectionProvider _protection = new();
	private FileStream? _file;

	internal Block Append(byte[] data)
	{
		var file = _file ??= CreateFile();
		var offset = file.Length;
		var bytes = Protector(offset).Protect(data);
		file.Position = offset;
		file.Write(bytes);
		return new(offset, bytes.Length);
	}

	internal byte[] Read(Block block)
	{
		var file = _file ?? throw new InvalidOperationException("No report blocks available.");
		file.Position = block.Offset;
		var bytes = new byte[block.Length];
		file.ReadExactly(bytes);
		return Protector(block.Offset).Unprotect(bytes);
	}

	private IDataProtector Protector(long offset) =>
		_protection.CreateProtector(offset.ToString(CultureInfo.InvariantCulture));

	private static FileStream CreateFile()
	{
		var options = new FileStreamOptions
		{
			Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
			Options = FileOptions.DeleteOnClose
		};
		if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		return new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
	}

	public void Dispose() => _file?.Dispose();
}
