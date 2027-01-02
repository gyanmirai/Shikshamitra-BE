using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace ShikshaMitra.Common.Middleware;

public sealed class UploadScanFilter(ClamUploadScanner scanner, ILogger<UploadScanFilter> logger)
	: IAsyncActionFilter
{
	public static bool IsRequired(string environmentName, IConfiguration settings)
	{
		if (string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase))
			return settings.GetValue<bool>("UploadScanning:EnableInDevelopment");

		return !string.Equals(environmentName, Environments.Staging, StringComparison.OrdinalIgnoreCase)
			|| !settings.GetValue<bool>("UploadScanning:PauseInStaging");
	}

	public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
	{
		var request = context.HttpContext.Request;
		if (request.HasFormContentType &&
			MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType) &&
			contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
		{
			var files = (await request.ReadFormAsync(request.HttpContext.RequestAborted)).Files;
			if (files.Count > 0 && !await AcceptAsync(context, files))
				return;
		}
		await next();
	}

	private async Task<bool> AcceptAsync(ActionExecutingContext context, IFormFileCollection files)
	{
		var aborted = context.HttpContext.RequestAborted;
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(aborted);
		deadline.CancelAfter(TimeSpan.FromSeconds(20));
		try
		{
			foreach (var file in files)
			{
				if (file.Length == 0)
					continue;
				await using var content = file.OpenReadStream();
				if (await scanner.IsCleanAsync(content, deadline.Token))
					continue;
				logger.LogWarning("Upload rejected by malware scanner. Trace {TraceId}", context.HttpContext.TraceIdentifier);
				context.Result = new UnprocessableEntityObjectResult(new ProblemDetails
				{
					Status = StatusCodes.Status422UnprocessableEntity,
					Title = "File rejected by the security scan."
				});
				return false;
			}
			return true;
		}
		catch (Exception ex) when (!aborted.IsCancellationRequested &&
			ex is IOException or SocketException or OperationCanceledException or InvalidDataException)
		{
			logger.LogError("Upload scan unavailable. Trace {TraceId}", context.HttpContext.TraceIdentifier);
			context.Result = new ObjectResult(new ProblemDetails
			{
				Status = StatusCodes.Status503ServiceUnavailable,
				Title = "File scanning is unavailable. Try again later."
			}) { StatusCode = StatusCodes.Status503ServiceUnavailable };
			return false;
		}
	}
}
