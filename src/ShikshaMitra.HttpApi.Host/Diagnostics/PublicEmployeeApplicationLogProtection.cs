using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serilog.Core;
using Serilog.Events;
using ShikshaMitra.Controllers.HR.Employees;
using ShikshaMitra.Controllers.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Employees.PersonalInfo;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Diagnostics;

public sealed class PublicEmployeeApplicationLogProtection : AuditLogContributor, ILogEventEnricher
{
	private const string TokenPathPrefix = PublicEmployeeApplicationController.RoutePath + "/";
	private const string RedactedPath = TokenPathPrefix + "{token}";

	public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
	{
		var pathRedacted = RedactLogPath(logEvent, propertyFactory, "Path");
		var requestPathRedacted = RedactLogPath(logEvent, propertyFactory, "RequestPath");
		if ((pathRedacted || requestPathRedacted) && logEvent.Properties.ContainsKey("QueryString"))
		{
			logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty("QueryString", string.Empty));
		}
	}

	public override void PostContribute(AuditLogContributionContext context)
	{
		var audit = context.AuditInfo;
		audit.Url = WithoutToken(audit.Url) ?? audit.Url;
		foreach (var action in audit.Actions)
		{
			if (ContainsSensitiveStaffData(action))
			{
				// Both controllers and application services can record the same input, including multipart JSON.
				action.Parameters = "{}";
			}
			else if (ContainsTokenParameter(action) && !string.IsNullOrEmpty(action.Parameters))
			{
				action.Parameters = RemoveTokenParameter(action.Parameters);
			}
		}
	}

	private static bool RedactLogPath(LogEvent logEvent, ILogEventPropertyFactory propertyFactory, string name)
	{
		if (!logEvent.Properties.TryGetValue(name, out var property) ||
			property is not ScalarValue { Value: string path } ||
			WithoutToken(path) is not { } redactedPath)
		{
			return false;
		}

		logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty(name, redactedPath));
		return true;
	}

	private static string? WithoutToken(string? path)
	{
		if (path is null || !path.StartsWith(TokenPathPrefix, StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		var queryStart = path.IndexOf('?');
		var route = queryStart >= 0 ? path[..queryStart] : path;
		return route.TrimEnd('/').EndsWith("/submit", StringComparison.OrdinalIgnoreCase)
			? RedactedPath + "/submit"
			: RedactedPath;
	}

	private static bool ContainsSensitiveStaffData(AuditLogActionInfo action) =>
		(action.MethodName is nameof(RunPayrollController.CreateAdjustmentAsync) or nameof(RunPayrollController.UpdateAdjustmentAsync) &&
			(action.ServiceName == typeof(RunPayrollController).FullName ||
			 action.ServiceName == typeof(RunPayrollAppService).FullName ||
			 action.ServiceName == typeof(IRunPayrollAppService).FullName ||
			 action.ServiceName == typeof(PayrollAdjustmentAppWorkflow).FullName)) ||
		action.ServiceName == typeof(PersonalInfoController).FullName ||
		action.ServiceName == typeof(PayrollController).FullName ||
		action.ServiceName == typeof(EmployeePayrollAppService).FullName ||
		action.ServiceName == typeof(IEmployeePayrollAppService).FullName ||
		action.ServiceName == typeof(EmployeePersonalInfoAppService).FullName ||
		action.ServiceName == typeof(IEmployeePersonalInfoAppService).FullName ||
		action.ServiceName == typeof(EmployeeIdentifierUniquenessService).FullName ||
		(action.MethodName == nameof(EmployeeApplicationController.FinalizeAsync) &&
			(action.ServiceName == typeof(EmployeeApplicationController).FullName ||
			 action.ServiceName == typeof(IEmployeeApplicationAppService).FullName ||
			 action.ServiceName == typeof(EmployeeApplicationAppService).FullName));

	private static bool ContainsTokenParameter(AuditLogActionInfo action) =>
		(action.ServiceName == typeof(EmployeeApplicationAppService).FullName &&
			action.MethodName is nameof(EmployeeApplicationAppService.GetPublicAsync) or nameof(EmployeeApplicationAppService.SubmitPublicAsync)) ||
		(action.ServiceName == typeof(PublicEmployeeApplicationController).FullName &&
			action.MethodName is nameof(PublicEmployeeApplicationController.GetAsync) or nameof(PublicEmployeeApplicationController.SubmitAsync));

	private static string RemoveTokenParameter(string parametersJson)
	{
		try
		{
			if (JsonNode.Parse(parametersJson) is JsonObject parameters)
			{
				parameters.Remove("token");
				return parameters.ToJsonString();
			}
		}
		catch (JsonException)
		{
			// The public credential must never reach a persisted audit action.
		}

		return "{}";
	}
}
