using System;
using System.Collections.Generic;
using System.Text.Json;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public sealed record AdmissionDocumentPhysicalReceipt(Guid ReceivedBy, string? ReceivedByName, DateTime ReceivedAt);

public partial class AdmissionApplication
{
	public IReadOnlyDictionary<string, AdmissionDocumentPhysicalReceipt> GetPhysicalDocumentReceipts(Guid stageId) =>
		ReadPhysicalDocumentReceipts(stageId);

	public bool RecordPhysicalDocumentReceipt(Guid stageId, string code, AdmissionDocumentPhysicalReceipt receipt)
	{
		var receipts = ReadPhysicalDocumentReceipts(stageId);
		if (!receipts.TryAdd(code, receipt)) return false;
		this.SetProperty(PhysicalReceiptProperty(stageId), JsonSerializer.Serialize(receipts));
		return true;
	}

	private Dictionary<string, AdmissionDocumentPhysicalReceipt> ReadPhysicalDocumentReceipts(Guid stageId) =>
		this.GetProperty<string>(PhysicalReceiptProperty(stageId)) is string json
			? JsonSerializer.Deserialize<Dictionary<string, AdmissionDocumentPhysicalReceipt>>(json) ?? new()
			: new();

	private static string PhysicalReceiptProperty(Guid stageId) => $"AdmissionPhysicalDocumentReceipts:{stageId:N}";
}
