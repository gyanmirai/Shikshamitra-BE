using System;
using System.Data.Common;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Controllers.HR.AttendanceAndLeaves;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.Middleware;

// Queue before tenant resolution and transaction reservation. A waiting gate must not hold a database connection.
public sealed class AttendanceDeviceAdmission : IMiddleware, IExceptionFilter, IDisposable
{
	private readonly ILogger<AttendanceDeviceAdmission> logger;
	private readonly ConcurrencyLimiter host;
	private readonly PartitionedRateLimiter<Guid> schools = PartitionedRateLimiter.Create<Guid, Guid>(school =>
		RateLimitPartition.GetConcurrencyLimiter(school, _ => Limits(1, 8)));

	public AttendanceDeviceAdmission(IConfiguration configuration, ILogger<AttendanceDeviceAdmission> logger)
	{
		this.logger = logger;
		var concurrency = configuration.GetValue("Attendance:DeviceConcurrency", 12);
		host = new ConcurrencyLimiter(Limits(concurrency, 64));
	}

	public async Task InvokeAsync(HttpContext context, RequestDelegate next)
	{
		if (!IsDeviceWrite(context) || context.User.Identity?.IsAuthenticated != true ||
			!Guid.TryParse(context.User.FindFirst(AbpClaimTypes.TenantId)?.Value, out var school))
		{
			await next(context);
			return;
		}

		// A claim selects a queue only. Normal tenant, account, permission and scope checks still run on admission.
		using var waiting = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
		waiting.CancelAfter(TimeSpan.FromSeconds(3));
		var admitted = false;
		try
		{
			using var gate = await schools.AcquireAsync(school, cancellationToken: waiting.Token);
			if (!gate.IsAcquired)
			{
				RetryLater(context, StatusCodes.Status429TooManyRequests);
				return;
			}

			using var slot = await host.AcquireAsync(cancellationToken: waiting.Token);
			if (!slot.IsAcquired)
			{
				RetryLater(context, StatusCodes.Status429TooManyRequests);
				return;
			}

			waiting.CancelAfter(Timeout.InfiniteTimeSpan);
			waiting.Token.ThrowIfCancellationRequested();
			admitted = true;
			await next(context);
		}
		catch (OperationCanceledException) when (!admitted && waiting.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
		{
			RetryLater(context, StatusCodes.Status429TooManyRequests);
		}
		catch (Exception error) when (IsConnectionLimit(context, error))
		{
			DatabaseBusy(context);
		}
	}

	// MVC can consume exceptions before they reach middleware. Handle the same transient failure in either layer.
	public void OnException(ExceptionContext context)
	{
		if (!IsDeviceWrite(context.HttpContext) || !IsConnectionLimit(context.HttpContext, context.Exception)) return;
		DatabaseBusy(context.HttpContext);
		context.Result = new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
		context.ExceptionHandled = true;
	}

	private static bool IsDeviceWrite(HttpContext context) =>
		HttpMethods.IsPost(context.Request.Method) &&
		context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo == typeof(AttendanceDeviceEventController);

	private static bool IsConnectionLimit(HttpContext context, Exception error) =>
		!context.Response.HasStarted && error.GetBaseException() is DbException { SqlState: "53300" };

	private void DatabaseBusy(HttpContext context)
	{
		logger.LogWarning("Database connection limit reached while processing attendance request {TraceId}", context.TraceIdentifier);
		RetryLater(context, StatusCodes.Status503ServiceUnavailable);
	}

	private static ConcurrencyLimiterOptions Limits(int permits, int queued) => new()
	{
		PermitLimit = permits,
		QueueLimit = queued,
		QueueProcessingOrder = QueueProcessingOrder.OldestFirst
	};

	private static void RetryLater(HttpContext context, int status)
	{
		context.Response.StatusCode = status;
		context.Response.Headers.RetryAfter = "1";
	}

	public void Dispose()
	{
		schools.Dispose();
		host.Dispose();
	}
}
