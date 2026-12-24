using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using ShikshaMitra.Controllers.HR.AttendanceAndLeaves;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Middleware;
using Shouldly;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[TestModule(TestTraits.Modules.HR)]
public class AttendanceDeviceAdmission_Tests
{
	[Fact]
	public async Task Busy_school_queues_eight_in_order_without_blocking_another_school()
	{
		using var admission = CreateAdmission(2);
		var school = Guid.NewGuid();
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var active = admission.InvokeAsync(Request(school), _ => release.Task);
		var order = new ConcurrentQueue<int>();
		var queued = Enumerable.Range(1, 8).Select(index => admission.InvokeAsync(Request(school), context =>
		{
			order.Enqueue(index);
			return Complete(context);
		})).ToArray();
		order.ShouldBeEmpty();
		queued.Any(task => task.IsCompleted).ShouldBeFalse();

		await AssertQueueFullAsync(admission, school);

		var other = Request(Guid.NewGuid());
		await admission.InvokeAsync(other, Complete);
		other.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
		order.ShouldBeEmpty();
		release.SetResult();
		await Task.WhenAll(queued.Append(active));
		order.ToArray().ShouldBe(Enumerable.Range(1, 8).ToArray());
	}

	[Fact]
	public async Task Host_bounds_the_waiting_list_across_distinct_schools()
	{
		using var admission = CreateAdmission(1);
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var active = admission.InvokeAsync(Request(Guid.NewGuid()), _ => release.Task);
		var schools = Enumerable.Range(0, 64).Select(_ => Request(Guid.NewGuid())).ToArray();
		var queued = schools.Select(context => admission.InvokeAsync(context, Complete)).ToArray();
		queued.Any(task => task.IsCompleted).ShouldBeFalse();
		await AssertQueueFullAsync(admission, Guid.NewGuid());
		release.SetResult();
		await Task.WhenAll(queued.Append(active));
		schools.ShouldAllBe(context => context.Response.StatusCode == StatusCodes.Status204NoContent);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Abort_while_waiting_for_school_or_host_preserves_capacity_for_next_request(bool sameSchool)
	{
		using var admission = CreateAdmission(1);
		var school = Guid.NewGuid();
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var active = admission.InvokeAsync(Request(school), _ => release.Task);
		var waitingSchool = sameSchool ? school : Guid.NewGuid();
		using var abort = new CancellationTokenSource();
		var cancelled = Request(waitingSchool);
		cancelled.RequestAborted = abort.Token;
		var pending = admission.InvokeAsync(cancelled, Unexpected);
		pending.IsCompleted.ShouldBeFalse();
		abort.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
		cancelled.Response.Headers.ContainsKey("Retry-After").ShouldBeFalse();

		var next = Request(waitingSchool);
		var retry = admission.InvokeAsync(next, Complete);
		retry.IsCompleted.ShouldBeFalse();
		release.SetResult();
		await Task.WhenAll(active, retry);
		next.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
	}

	[Fact]
	public async Task Only_connection_exhaustion_returns_503_and_both_error_paths_release_permits()
	{
		using var admission = CreateAdmission(1);
		var school = Guid.NewGuid();
		var busy = Request(school);
		await admission.InvokeAsync(busy, _ => throw new InvalidOperationException("Wrapped",
			new PostgresException("Connection limit reached", "ERROR", "ERROR", "53300")));
		busy.Response.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
		busy.Response.Headers.RetryAfter.ToString().ShouldBe("1");

		var failure = new PostgresException("Missing relation", "ERROR", "ERROR", "42P01");
		var thrown = await Assert.ThrowsAsync<PostgresException>(() => admission.InvokeAsync(Request(school), _ => throw failure));
		thrown.ShouldBeSameAs(failure);
		var next = Request(school);
		await admission.InvokeAsync(next, Complete);
		next.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
	}

	[Theory]
	[InlineData("GET", typeof(AttendanceDeviceEventController))]
	[InlineData("POST", typeof(TakeAttendanceController))]
	public async Task Reads_and_unrelated_writes_bypass_a_full_host(string method, Type controller)
	{
		using var admission = CreateAdmission(1);
		var school = Guid.NewGuid();
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var active = admission.InvokeAsync(Request(school), _ => release.Task);
		var bypass = Request(school, method, controller);
		await admission.InvokeAsync(bypass, Complete);
		bypass.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
		release.SetResult();
		await active;
	}

	private static AttendanceDeviceAdmission CreateAdmission(int concurrency) => new(
		new ConfigurationManager { ["Attendance:DeviceConcurrency"] = concurrency.ToString(CultureInfo.InvariantCulture) },
		NullLogger<AttendanceDeviceAdmission>.Instance);

	private static async Task AssertQueueFullAsync(AttendanceDeviceAdmission admission, Guid school)
	{
		var excess = Request(school);
		var rejection = admission.InvokeAsync(excess, Unexpected);
		rejection.IsCompleted.ShouldBeTrue();
		await rejection;
		excess.Response.StatusCode.ShouldBe(StatusCodes.Status429TooManyRequests);
		excess.Response.Headers.RetryAfter.ToString().ShouldBe("1");
	}

	private static DefaultHttpContext Request(Guid school, string method = "POST", Type? controller = null)
	{
		var context = new DefaultHttpContext();
		context.Request.Method = method;
		context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.TenantId, school.ToString())], "test"));
		var action = new ControllerActionDescriptor { ControllerTypeInfo = (controller ?? typeof(AttendanceDeviceEventController)).GetTypeInfo() };
		context.SetEndpoint(new Endpoint(Complete, new EndpointMetadataCollection(action), "Attendance"));
		return context;
	}

	private static Task Complete(HttpContext context)
	{
		context.Response.StatusCode = StatusCodes.Status204NoContent;
		return Task.CompletedTask;
	}

	private static Task Unexpected(HttpContext _) => throw new InvalidOperationException("Waiting or rejected request entered the pipeline.");
}
