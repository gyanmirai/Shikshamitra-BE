using System;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

internal sealed class HrReportStoredExportRequest
{
	public HrReportRequestDto? Request { get; set; }
	public HrReportExportScopeSnapshot? Scope { get; set; }
	public Guid GenerationId { get; set; }
}

internal static class HrReportStoredExportRequestSerializer
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
	{
		PropertyNameCaseInsensitive = true
	};

	public static string Serialize(
		HrReportRequestDto request,
		HrReportExportScopeSnapshot scope,
		Guid generationId) =>
		JsonSerializer.Serialize(new HrReportStoredExportRequest
		{
			Request = request,
			Scope = scope,
			GenerationId = generationId
		}, JsonOptions);

	public static HrReportRequestDto? DeserializeRequest(string requestJson) =>
		ReadEnvelope(requestJson)?.Request ?? TryRead<HrReportRequestDto>(requestJson);

	public static HrReportExportScopeSnapshot? DeserializeScope(string requestJson)
	{
		var storedScope = ReadEnvelope(requestJson)?.Scope;
		if (storedScope?.Version != HrReportExportScopeSnapshot.CurrentVersion || storedScope.MediumStageIds == null)
			return null;

		storedScope.MediumStageIds = storedScope.MediumStageIds.Where(id => id != Guid.Empty).Distinct().Order().ToList();
		return storedScope;
	}

	public static Guid? DeserializeGenerationId(string requestJson)
	{
		var id = ReadEnvelope(requestJson)?.GenerationId;
		return id == Guid.Empty ? null : id;
	}

	private static HrReportStoredExportRequest? ReadEnvelope(string json) =>
		TryRead<HrReportStoredExportRequest>(json) is { Request: not null, Scope: not null } stored ? stored : null;

	private static T? TryRead<T>(string json) where T : class
	{
		try
		{
			return JsonSerializer.Deserialize<T>(json, JsonOptions);
		}
		catch (JsonException)
		{
			return null;
		}
	}
}
