using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShikshaMitra.Common.Middleware;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Controllers.HostTenants;
using ShikshaMitra.Controllers.HR.AttendanceAndLeaves;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Dashboard;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Shouldly;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.FeatureManagement.EntityFrameworkCore;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.PermissionManagement.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Middleware;

// The diagnostic listeners and ThreadPool settings are process-wide. Another
// live test host would also record the synthetic database and Npgsql events.
[CollectionDefinition(nameof(ApiRequestTimingCollection), DisableParallelization = true)]
public sealed class ApiRequestTimingCollection { }

[Collection(nameof(ApiRequestTimingCollection))]
public class ApiRequestTiming_Tests
{
	[Fact]
	public async Task School_entry_precedes_module_activation_and_an_optional_failure_does_not_stop_preparation()
	{
		var attempts = new ConcurrentQueue<Type>();
		var services = new ServiceCollection();
		void Record<T>() where T : class => services.AddScoped<T>(_ =>
		{
			attempts.Enqueue(typeof(T));
			throw new InvalidOperationException("Simulated activation failure");
		});
		Record<AcademicYearAppService>();
		Record<UserScopeAppService>();
		Record<ILibraryDashboardAppService>();
		Record<IBookAppService>();
		Record<ILibraryMemberAppService>();
		Record<IAttendanceRegisterAppService>();
		Record<AttendanceRegisterTimingReader>();
		Record<ITakeAttendanceAppService>();
		Record<INotificationInboxAppService>();
		Record<IPayrollPreviewRunAppService>();
		Record<IHrReportingWorkspaceAppService>();
		Record<IHrTableExportAppService>();
		Record<IAdmissionInquiryAppService>();

		await using var provider = services.BuildServiceProvider();
		var lifetime = Substitute.For<IHostApplicationLifetime>();
		lifetime.ApplicationStarted.Returns(new CancellationToken(true));
		using var warmup = new HrReadActivationWarmup(provider.GetRequiredService<IServiceScopeFactory>(),
			NullLogger<HrReadActivationWarmup>.Instance, new AttendanceRegisterModelChoice(), lifetime);

		await warmup.StartAsync(CancellationToken.None);
		await warmup.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

		attempts.ToArray().ShouldBe(new[]
		{
			typeof(AcademicYearAppService), typeof(UserScopeAppService), typeof(IAttendanceRegisterAppService),
			typeof(ILibraryDashboardAppService), typeof(IBookAppService), typeof(ILibraryMemberAppService),
			typeof(AttendanceRegisterTimingReader),
			typeof(INotificationInboxAppService), typeof(IPayrollPreviewRunAppService),
			typeof(IHrReportingWorkspaceAppService), typeof(IHrTableExportAppService), typeof(IAdmissionInquiryAppService)
		});
	}

	[Fact]
	public async Task Hr_warmup_prepares_settings_first_and_runs_once_across_module_and_host_start()
	{
		var payroll = Substitute.For<IPayrollPreviewRunAppService, IDisposable>();
		var register = Substitute.For<IAttendanceRegisterAppService, IDisposable>();
		var reports = Substitute.For<IHrReportingWorkspaceAppService, IDisposable>();
		var tables = Substitute.For<IHrTableExportAppService, IDisposable>();
		var search = Substitute.For<IEmployeeSearchAppService, IDisposable>();
		var branding = Substitute.For<ISchoolIdentityAppService, IDisposable>();
		var deadlines = Substitute.For<IAppraisalAppService, IDisposable>();
		var inbox = Substitute.For<INotificationInboxAppService, IDisposable>();
		var inquiries = Substitute.For<IAdmissionInquiryAppService, IDisposable>();
		var applications = Substitute.For<IAdmissionApplicationAppService, IDisposable>();
		var history = Substitute.For<ICompensationRevisionAppService, IDisposable>();
		var activation = Substitute.For<IEmployeeStatusAppService, IDisposable>();
		var options = Substitute.For<IEsiPolicyAppService, IDisposable>();
		var profile = Substitute.For<IEmployeeStatutoryProfileAppService, IDisposable>();
		var coverage = Substitute.For<IPfCoverageAppService, IDisposable>();
		var rules = Substitute.For<IProvidentFundAppService, IDisposable>();
		var staff = Substitute.For<IEmployeeProfileAppService, IDisposable>();
		var templates = Substitute.For<ISalaryTemplateAppService, IDisposable>();
		var configuration = Substitute.For<IEsiConfigurationAppService, IDisposable>();
		var impact = Substitute.For<IEsiStatutoryAppService, IDisposable>();
		var settings = Substitute.For<SettingManagementDbContext>(new DbContextOptionsBuilder<SettingManagementDbContext>().UseNpgsql().Options);
		var access = Substitute.For<AccessReadDbContext>(new DbContextOptionsBuilder<AccessReadDbContext>().UseNpgsql().Options);
		var dbOptions = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options;
		var database = Substitute.For<ShikshaMitraDbContext>(dbOptions, null);
		// The later Finance plans each resolve their own scoped context. Check
		// disposal per scope while keeping the HR model activation order observable.
		var planContexts = new List<ShikshaMitraDbContext>();
		var modelScopeCreated = false;
		// Use an isolated, empty relational model so another test cannot have warmed it already.
		await using var metadata = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var model = metadata.Model;
		model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldBeNull();
		ThreadPool.GetMinThreads(out var before, out var ioBefore);
		var during = 0;
		database.Model.Returns(call =>
		{
			ThreadPool.GetMinThreads(out during, out _);
			return model;
		});
		await using var account = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		access.Model.Returns(account.Model);
		await using var identity = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var authentication = Substitute.For<AuthenticationDbContext>(new DbContextOptionsBuilder<AuthenticationDbContext>().UseNpgsql().Options);
		authentication.Model.Returns(identity.Model);
		await using var directory = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var readOnly = Substitute.For<EmployeeDirectoryDbContext>(new DbContextOptionsBuilder<EmployeeDirectoryDbContext>().UseNpgsql().Options);
		readOnly.Model.Returns(directory.Model);
		await using var grant = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var clients = Substitute.For<OpenIddictDbContext>(new DbContextOptionsBuilder<OpenIddictDbContext>().UseNpgsql().Options);
		clients.Model.Returns(grant.Model);
		await using var audit = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var logs = Substitute.For<AbpAuditLoggingDbContext>(new DbContextOptionsBuilder<AbpAuditLoggingDbContext>().UseNpgsql().Options);
		logs.Model.Returns(audit.Model);
		await using var permissionModel = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var permissions = Substitute.For<PermissionManagementDbContext>(new DbContextOptionsBuilder<PermissionManagementDbContext>().UseNpgsql().Options);
		permissions.Model.Returns(permissionModel.Model);
		await using var featureModel = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var features = Substitute.For<FeatureManagementDbContext>(new DbContextOptionsBuilder<FeatureManagementDbContext>().UseNpgsql().Options);
		features.Model.Returns(featureModel.Model);
		var activations = 0;
		await using var provider = new ServiceCollection()
			.AddScoped(_ => settings)
			.AddScoped(_ => access)
			.AddScoped(_ => clients)
			.AddScoped(_ => logs)
			.AddScoped(_ => permissions)
			.AddScoped(_ => features)
			.AddScoped(_ => authentication)
			.AddScoped(_ => readOnly)
			.AddScoped(_ =>
			{
				if (!modelScopeCreated)
				{
					modelScopeCreated = true;
					return database;
				}
				var context = Substitute.For<ShikshaMitraDbContext>(dbOptions, null);
				planContexts.Add(context);
				return context;
			})
			.AddScoped(_ => reports)
			.AddScoped(_ => tables)
			.AddScoped(_ => search)
			.AddScoped(_ => branding)
			.AddScoped(_ => deadlines)
			.AddScoped(_ => inbox)
			.AddScoped(_ => inquiries)
			.AddScoped(_ => applications)
			.AddScoped(_ => history)
			.AddScoped(_ => activation)
			.AddScoped(_ => options)
			.AddScoped(_ => profile)
			.AddScoped(_ => coverage)
			.AddScoped(_ => rules)
			.AddScoped(_ => staff)
			.AddScoped(_ => templates)
			.AddScoped(_ => configuration)
			.AddScoped(_ => impact)
			.AddScoped<IAttendanceRegisterAppService>(_ => register)
			.AddScoped<IPayrollPreviewRunAppService>(_ =>
			{
				activations++;
				return payroll;
			})
			.BuildServiceProvider();
		var registerModel = new AttendanceRegisterModelChoice();
		var lifetime = Substitute.For<IHostApplicationLifetime>();
		lifetime.ApplicationStarted.Returns(new CancellationToken(true));
		using var warmup = new HrReadActivationWarmup(provider.GetRequiredService<IServiceScopeFactory>(),
			NullLogger<HrReadActivationWarmup>.Instance, registerModel, lifetime);

		await warmup.StartAsync(CancellationToken.None);
		var preparation = warmup.ExecuteTask!;
		await warmup.AdmissionMetadataReady.WaitAsync(TimeSpan.FromSeconds(10));
		await preparation.WaitAsync(TimeSpan.FromSeconds(10));
		await warmup.StartAsync(CancellationToken.None);
		warmup.ExecuteTask.ShouldBeSameAs(preparation);
		registerModel.UseSummary().ShouldBeFalse();
		ThreadPool.GetMinThreads(out var after, out var ioAfter);
		after.ShouldBe(before);
		ioAfter.ShouldBe(ioBefore);
		during.ShouldBe(before == Environment.ProcessorCount && before is > 1 and < 10 ? 10 : before);

		Received.InOrder(() =>
		{
			_ = settings.Model;
			_ = access.Model;
			_ = authentication.Model;
			_ = readOnly.Model;
			_ = clients.Model;
			_ = logs.Model;
			_ = permissions.Model;
			_ = features.Model;
			if (Environment.ProcessorCount == 1) _ = database.Model;
		});
		_ = settings.Received(1).Model;
		await settings.Received(1).DisposeAsync();
		_ = access.Received(1).Model;
		account.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await access.Received(1).DisposeAsync();
		_ = authentication.Received(1).Model;
		identity.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await authentication.Received(1).DisposeAsync();
		_ = readOnly.Received(1).Model;
		directory.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await readOnly.Received(1).DisposeAsync();
		_ = clients.Received(1).Model;
		grant.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await clients.Received(1).DisposeAsync();
		_ = logs.Received(1).Model;
		audit.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await logs.Received(1).DisposeAsync();
		_ = permissions.Received(1).Model;
		permissionModel.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await permissions.Received(1).DisposeAsync();
		_ = features.Received(1).Model;
		featureModel.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await features.Received(1).DisposeAsync();
		_ = database.Received(1).Model;
		model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		await database.Received(1).DisposeAsync();
		foreach (var context in planContexts)
			await context.Received(1).DisposeAsync();
		Received.InOrder(() =>
		{
			((IDisposable)register).Dispose();
			if (Environment.ProcessorCount > 1) ((IDisposable)branding).Dispose();
			((IDisposable)search).Dispose();
			if (Environment.ProcessorCount == 1) ((IDisposable)branding).Dispose();
			((IDisposable)deadlines).Dispose();
			((IDisposable)inbox).Dispose();
			((IDisposable)payroll).Dispose();
			((IDisposable)reports).Dispose();
			((IDisposable)tables).Dispose();
		});
		Received.InOrder(() =>
		{
			_ = database.DisposeAsync();
			((IDisposable)inquiries).Dispose();
		});
		Received.InOrder(() =>
		{
			_ = database.DisposeAsync();
			((IDisposable)payroll).Dispose();
		});
		reports.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		tables.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		search.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		branding.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		deadlines.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		inbox.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		inquiries.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		applications.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		var staffServices = new object[] { history, activation, options, profile, coverage, rules,
			staff, templates, configuration, impact };
		foreach (var service in staffServices)
			service.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		Received.InOrder(() =>
		{
			if (Environment.ProcessorCount == 1)
			{
				((IDisposable)inbox).Dispose();
				((IDisposable)applications).Dispose();
			}
			((IDisposable)history).Dispose();
			((IDisposable)activation).Dispose();
			((IDisposable)options).Dispose();
			((IDisposable)profile).Dispose();
			((IDisposable)coverage).Dispose();
			((IDisposable)rules).Dispose();
			((IDisposable)staff).Dispose();
			((IDisposable)templates).Dispose();
			((IDisposable)configuration).Dispose();
			((IDisposable)impact).Dispose();
			if (Environment.ProcessorCount > 1)
			{
				((IDisposable)inbox).Dispose();
				((IDisposable)payroll).Dispose();
			}
		});

		activations.ShouldBe(1);
		payroll.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
		register.ReceivedCalls().ShouldHaveSingleItem().GetMethodInfo().Name.ShouldBe(nameof(IDisposable.Dispose));
	}

	[Fact]
	public async Task School_entry_prepares_only_the_four_read_actions_after_start_without_invoking_them()
	{
		static ControllerActionDescriptor ActionFor<T>(string method) => new()
		{
			ControllerTypeInfo = typeof(T).GetTypeInfo(),
			MethodInfo = typeof(T).GetMethod(method)!
		};
		var actions = new[]
		{
			ActionFor<HostSessionController>(nameof(HostSessionController.GetAsync)),
			ActionFor<AcademicYearAppService>(nameof(AcademicYearAppService.GetListAsync)),
			ActionFor<UserScopeAppService>(nameof(UserScopeAppService.GetUserScopeHierarchyAsync)),
			ActionFor<AttendanceRegisterController>(nameof(AttendanceRegisterController.GetGroupedAsync)),
			ActionFor<AttendanceRegisterController>(nameof(AttendanceRegisterController.GetAsync))
		};
		var descriptors = Substitute.For<IActionDescriptorCollectionProvider>();
		descriptors.ActionDescriptors.Returns(new ActionDescriptorCollection(actions, 1));
		var factory = Substitute.For<IActionInvokerFactory>();
		var invoker = Substitute.For<IActionInvoker>();
		var prepared = new List<ActionContext>();
		factory.CreateInvoker(Arg.Any<ActionContext>()).Returns(call =>
		{
			prepared.Add(call.Arg<ActionContext>());
			return invoker;
		});
		await using var services = new ServiceCollection().AddSingleton(descriptors).AddSingleton(factory).BuildServiceProvider();
		using var started = new CancellationTokenSource();
		var lifetime = Substitute.For<IHostApplicationLifetime>();
		lifetime.ApplicationStarted.Returns(started.Token);
		using var warmup = new HrReadActivationWarmup(services.GetRequiredService<IServiceScopeFactory>(),
			NullLogger<HrReadActivationWarmup>.Instance, new AttendanceRegisterModelChoice(), lifetime);
		await warmup.StartAsync(CancellationToken.None);
		await warmup.AdmissionMetadataReady.WaitAsync(TimeSpan.FromSeconds(10));
		prepared.ShouldBeEmpty();
		await started.CancelAsync();
		await warmup.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
		prepared.Count.ShouldBe(Environment.ProcessorCount > 1 ? 4 : 0);
		for (var index = 0; index < prepared.Count; index++)
		{
			prepared[index].ActionDescriptor.ShouldBeSameAs(actions[index]);
			prepared[index].HttpContext.Request.Method.ShouldBe(HttpMethods.Get);
		}
		await invoker.DidNotReceive().InvokeAsync();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Register_prepares_independently_of_salary_on_multicore_and_skips_a_selected_regular_model(bool regularReady)
	{
		using var started = new CancellationTokenSource();
		var lifetime = Substitute.For<IHostApplicationLifetime>();
		lifetime.ApplicationStarted.Returns(started.Token);
		var units = Substitute.For<IUnitOfWorkManager>();
		var read = Substitute.For<IUnitOfWork>();
		read.Items.Returns(new System.Collections.Generic.Dictionary<string, object>());
		read.Options.Returns(new AbpUnitOfWorkOptions { IsTransactional = false });
		var salary = Substitute.For<IUnitOfWork>();
		salary.Items.Returns(new Dictionary<string, object>());
		salary.Options.Returns(new AbpUnitOfWorkOptions { IsTransactional = false });
		var early = Environment.ProcessorCount > 1 && !regularReady;
		var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		read.When(unit => unit.Dispose()).Do(_ => prepared.TrySetResult());
		units.Begin(Arg.Any<AbpUnitOfWorkOptions>(), true).Returns(early ? read : salary, early ? salary : read);
		await using var metadata = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
			.UseNpgsql().EnableServiceProviderCaching(false).Options);
		var db = Substitute.For<ShikshaMitraDbContext>(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options, null);
		db.Model.Returns(metadata.Model);
		await using var scope = new ServiceCollection().AddSingleton(db).BuildServiceProvider();
		read.ServiceProvider.Returns(scope);
		salary.ServiceProvider.Returns(scope);
		await using var provider = new ServiceCollection().AddSingleton(units).BuildServiceProvider();
		var choice = new AttendanceRegisterModelChoice();
		if (regularReady) choice.RegularModelReady();
		using var warmup = new HrReadActivationWarmup(provider.GetRequiredService<IServiceScopeFactory>(),
			NullLogger<HrReadActivationWarmup>.Instance, choice, lifetime);
		await warmup.StartAsync(CancellationToken.None);
		await warmup.AdmissionMetadataReady.WaitAsync(TimeSpan.FromSeconds(10));
		warmup.ExecuteTask!.IsCompleted.ShouldBeFalse();
		if (early)
		{
			await prepared.Task.WaitAsync(TimeSpan.FromSeconds(10));
			AttendanceSummaryRead.IsActive(read).ShouldBeTrue();
			_ = db.Received(1).Model;
		}
		else _ = db.DidNotReceive().Model;
		SalaryEditorRead.IsActive(salary).ShouldBeFalse();
		await started.CancelAsync();
		await warmup.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
		SalaryEditorRead.IsActive(salary).ShouldBeTrue();
		await salary.Received(1).CompleteAsync(Arg.Any<CancellationToken>());
		salary.Received(1).Dispose();
		if (regularReady)
		{
			units.Received(1).Begin(Arg.Any<AbpUnitOfWorkOptions>(), true);
			_ = db.Received(1).Model;
			choice.UseSummary().ShouldBeFalse();
			return;
		}
		_ = db.Received(2).Model;
		metadata.Model.FindRuntimeAnnotation(RelationalAnnotationNames.RelationalModel).ShouldNotBeNull();
		AttendanceSummaryRead.IsActive(read).ShouldBeTrue();
		await read.Received(1).CompleteAsync(Arg.Any<CancellationToken>());
		read.Received(1).Dispose();
		choice.RegularModelReady();
		choice.UseSummary().ShouldBeFalse();
	}

	[Fact]
	public async Task Should_Report_Real_Database_Timing_Without_Logging_Request_Or_Sql_Secrets()
	{
		var observer = new ApiRequestTimingObserver();
		await observer.StartAsync(CancellationToken.None);
		try
		{
			var logger = new RecordingLogger();
			using var server = CreateServer(logger, async context =>
			{
				context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask,
					RoutePatternFactory.Parse("/api/test/{id}"), 0, null, "Timing test"));
				await using var database = new TimingDbContext(new DbContextOptionsBuilder<TimingDbContext>()
					.UseSqlite("Data Source=:memory:").EnableServiceProviderCaching(false).Options);
				await database.Database.ExecuteSqlRawAsync("SELECT 'private-sql-value'");
				context.Response.StatusCode = StatusCodes.Status202Accepted;
				await context.Response.WriteAsync("unchanged response");
			});
			using var client = server.CreateClient();
			client.DefaultRequestHeaders.Authorization = new("Bearer", "private-token");
			using var response = await client.GetAsync("/api/test/private-applicant?password=private-query");
			response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
			(await response.Content.ReadAsStringAsync()).ShouldBe("unchanged response");
			var timing = string.Join(",", response.Headers.GetValues("Server-Timing"));
			timing.ShouldContain("app;dur=");
			timing.ShouldContain("db;dur=");
			timing.ShouldContain("db-open;dur=");
			logger.Messages.Count.ShouldBe(1);
			var message = logger.Messages[0];
			message.ShouldContain("DbCommandCount=1");
			message.ShouldContain("DbOpenCount=1");
			message.ShouldContain("PgPhysicalOpens=0");
			message.ShouldContain("Route=/api/test/{id}");
			message.ShouldNotContain("private-");
			message.ShouldNotContain("SELECT");
		}
		finally
		{
			await observer.StopAsync(CancellationToken.None);
		}
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	public async Task Should_Report_Only_Reached_Phases_When_Enabled(bool enabled, bool deny)
	{
		var logger = new RecordingLogger();
		using var server = CreateServer(logger, context => context.Response.WriteAsync("ok"),
			includePhases: enabled, denyBeforeEndpoint: deny);
		using var client = server.CreateClient();
		using var response = await client.GetAsync("/api/test");
		response.StatusCode.ShouldBe(deny ? HttpStatusCode.Forbidden : HttpStatusCode.OK);
		var timing = string.Join(",", response.Headers.GetValues("Server-Timing"));
		timing.ShouldContain("app;dur=");
		if (enabled)
		{
			timing.ShouldContain(", pre-auth;dur=");
			if (deny)
			{
				timing.ShouldNotContain(", auth;dur=");
				timing.ShouldNotContain(", post-auth;dur=");
				timing.ShouldNotContain(", endpoint;dur=");
			}
			else
			{
				timing.ShouldContain(", auth;dur=");
				timing.ShouldContain(", post-auth;dur=");
				timing.ShouldContain(", endpoint;dur=");
			}
		}
		else
		{
			timing.ShouldNotContain(", pre-auth;dur=");
			timing.ShouldNotContain(", endpoint;dur=");
		}
	}

	[Fact]
	public async Task Should_Separate_Physical_Opens_From_Queued_Checkouts_Without_Recording_Tags()
	{
		using var meter = new Meter("Npgsql");
		var opens = meter.CreateHistogram<double>("db.client.connection.npgsql.create_time", "s");
		var queue = meter.CreateUpDownCounter<int>("db.client.connection.npgsql.pending_requests");
		var pool = new KeyValuePair<string, object?>("db.client.connection.pool.name", "private-pool");
		var observer = new ApiRequestTimingObserver();
		await observer.StartAsync(CancellationToken.None);
		try
		{
			var logger = new RecordingLogger();
			using var server = CreateServer(logger, async context =>
			{
				if (context.Request.Path == "/api/test")
				{
					opens.Record(0.125, pool);
					queue.Add(1, pool);
					await Task.Yield();
					queue.Add(-1, pool);
				}
				await context.Response.WriteAsync("ok");
			});
			using var client = server.CreateClient();
			using var first = await client.GetAsync("/api/test");
			logger.Messages[0].ShouldContain("PgPhysicalOpens=1 PgPhysicalOpenMs=125 PgPoolWaits=1");
			logger.Messages[0].ShouldNotContain("private-");
			using var second = await client.GetAsync("/api/other");
			logger.Messages[1].ShouldContain("PgPhysicalOpens=0 PgPhysicalOpenMs=0 PgPoolWaits=0 PgPoolWaitMs=0");
		}
		finally
		{
			await observer.StopAsync(CancellationToken.None);
		}
	}

	[Theory]
	[InlineData(true, "GET", "/api/hr/attendance/register/grouped", true)]
	[InlineData(false, "GET", "/api/hr/attendance/register/grouped", false)]
	[InlineData(true, "POST", "/api/hr/attendance/register/grouped", false)]
	[InlineData(true, "GET", "/api/hr/attendance/register", false)]
	public async Task Register_timings_require_diagnostics_and_exact_read(bool enabled, string method, string path, bool expected)
	{
		var observer = new ApiRequestTimingObserver();
		await observer.StartAsync(CancellationToken.None);
		try
		{
			using var server = CreateServer(new RecordingLogger(), async context =>
			{
				RegisterReadDiagnostics.Mark(RegisterPhase.Entry);
				await Task.Yield();
				RegisterReadDiagnostics.Mark(RegisterPhase.Calendar);
				RegisterReadDiagnostics.Mark(RegisterPhase.Calendar);
				await context.Response.WriteAsync("ok");
			}, includePhases: enabled);
			using var client = server.CreateClient();
			using var request = new HttpRequestMessage(new HttpMethod(method), path + "?employeeId=private-value");
			using var response = await client.SendAsync(request);
			var metrics = string.Join(",", response.Headers.GetValues("Server-Timing"));
			metrics.Contains("att-entry;dur=").ShouldBe(expected);
			metrics.Split("att-calendar;dur=").Length.ShouldBe(expected ? 2 : 1);
			metrics.ShouldNotContain("att-punches");
			metrics.ShouldNotContain("private-value");
		}
		finally
		{
			await observer.StopAsync(CancellationToken.None);
		}
	}

	[Fact]
	public async Task Should_Report_Payroll_Phases_Only_For_Matching_Reads()
	{
		var observer = new ApiRequestTimingObserver();
		await observer.StartAsync(CancellationToken.None);
		try
		{
			var logger = new RecordingLogger();
			using var server = CreateServer(logger, async context =>
			{
				var scope = ApiRequestTimingScope.Current;
				scope!.RecordPayrollCheckpoint(PayrollReadCheckpoint.RoutingCompleted);
				scope.RecordPayrollCheckpoint(PayrollReadCheckpoint.AuthenticationCompleted);
				PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PermissionCheckStarted);
				PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PermissionIdentityResolved);
				PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PermissionProvidersChecked);
				scope.RecordPayrollCheckpoint(PayrollReadCheckpoint.AuthorizationCompleted);
				PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.ActionStarted);
				await Task.Yield();
				PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.ServiceStarted);
				PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PageRead);
				PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.ActionCompleted);
				await context.Response.WriteAsync("unchanged response");
			}, includePhases: true);
			using var client = server.CreateClient();
			using var payroll = await client.GetAsync("/api/payroll/run/register?month=private-value");
			var payrollTiming = string.Join(",", payroll.Headers.GetValues("Server-Timing"));
			payrollTiming.ShouldContain("endpoint;dur=");
			payrollTiming.ShouldContain("payroll-routing;dur=");
			payrollTiming.ShouldContain("payroll-authentication;dur=");
			payrollTiming.ShouldContain("payroll-policy-resolution;dur=");
			payrollTiming.ShouldContain("payroll-permission-identity;dur=");
			payrollTiming.ShouldContain("payroll-permission-providers;dur=");
			payrollTiming.ShouldContain("payroll-authorization-end;dur=");
			payrollTiming.ShouldContain("payroll-mvc-action-filters;dur=");
			payrollTiming.ShouldContain("payroll-service-entry;dur=");
			payrollTiming.ShouldContain("payroll-page;dur=");
			payrollTiming.ShouldContain("payroll-action-exit;dur=");
			payrollTiming.ShouldContain("payroll-response-headers;dur=");
			payrollTiming.ShouldNotContain("payroll-count;dur=");
			payrollTiming.ShouldNotContain("private-value");
			logger.Messages[0].ShouldContain("PayrollPhases=payroll-routing");
			logger.Messages[0].ShouldNotContain("private-value");

			using var other = await client.GetAsync("/api/test");
			string.Join(",", other.Headers.GetValues("Server-Timing")).ShouldNotContain("payroll-");
		}
		finally
		{
			await observer.StopAsync(CancellationToken.None);
		}
	}

	[Fact]
	public async Task Should_Observe_Framework_Mvc_Events_Only_On_Payroll_Reads()
	{
		using var server = new TestServer(new WebHostBuilder()
			.ConfigureServices(services =>
			{
				services.AddControllers().AddApplicationPart(typeof(PayrollMvcTimingTestController).Assembly);
				services.AddHostedService<ApiRequestTimingObserver>();
			})
			.Configure(app =>
			{
				app.UseMiddleware<ApiRequestTimingMiddleware>();
				app.UseRouting();
				app.UseEndpoints(endpoints => endpoints.MapControllers());
			}));
		using var client = server.CreateClient();
		using var payroll = await client.GetAsync("/api/payroll/run/previews/current?month=private-value");
		payroll.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await payroll.Content.ReadAsStringAsync()).ShouldBe("private-value");
		var timing = string.Join(",", payroll.Headers.GetValues("Server-Timing"));
		timing.ShouldContain("payroll-mvc-invoker-setup;dur=");
		timing.ShouldContain("payroll-mvc-controller-activation;dur=");
		timing.ShouldContain("payroll-mvc-model-binding;dur=");
		timing.ShouldContain("payroll-mvc-action-filters;dur=");
		timing.ShouldNotContain("private-value");

		using var unrelated = await client.GetAsync("/api/timing-test?month=other");
		unrelated.StatusCode.ShouldBe(HttpStatusCode.OK);
		string.Join(",", unrelated.Headers.GetValues("Server-Timing")).ShouldNotContain("payroll-");
	}

	[Fact]
	public async Task Should_Leave_NonApi_Requests_And_Exceptions_Unchanged()
	{
		var logger = new RecordingLogger();
		using var server = CreateServer(logger, context => context.Response.WriteAsync("ok"));
		using var client = server.CreateClient();
		using var response = await client.GetAsync("/health");
		response.Headers.Contains("Server-Timing").ShouldBeFalse();
		logger.Messages.ShouldBeEmpty();

		var expected = new InvalidOperationException("test exception");
		var context = new DefaultHttpContext();
		context.Request.Path = "/api/test";
		var middleware = new ApiRequestTimingMiddleware(_ => throw expected, logger, new ConfigurationBuilder().Build());
		var actual = await Should.ThrowAsync<InvalidOperationException>(() => middleware.InvokeAsync(context));
		actual.ShouldBeSameAs(expected);
		ApiRequestTimingScope.Current.ShouldBeNull();
	}

	[Fact]
	public async Task Should_Record_Fast_Authentication_Challenges_Without_Header_Values_Or_Request_Data()
	{
		var logger = new RecordingLogger();
		using var server = CreateServer(logger, context =>
		{
			context.Response.StatusCode = StatusCodes.Status401Unauthorized;
			return Task.CompletedTask;
		}, threshold: "60000");
		using var client = server.CreateClient();
		client.DefaultRequestHeaders.Add("Authorization", "Bearer synthetic-secret");
		using var response = await client.GetAsync("/api/private-record-id?email=private-value");
		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		var message = logger.Messages.ShouldHaveSingleItem();
		message.ShouldContain("ApiAuthenticationChallenge TraceId=");
		message.ShouldContain("AuthenticatedPrincipal=False HasAuthorizationHeader=True");
		message.ShouldNotContain("synthetic-secret");
		message.ShouldNotContain("private-value");
		message.ShouldNotContain("private-record-id");
	}

	[Fact]
	public async Task Concurrent_Request_Counters_Should_Remain_Isolated_And_Restore_Outer_Scope()
	{
		using var outer = ApiRequestTimingScope.Start();
		async Task MeasureAsync(int count)
		{
			using var scope = ApiRequestTimingScope.Start();
			await Task.Yield();
			for (var i = 0; i < count; i++) scope.RecordCommand(TimeSpan.FromMilliseconds(i + 1));
			scope.CommandCount.ShouldBe(count);
			scope.MaxCommandMilliseconds.ShouldBe(count);
		}
		await Task.WhenAll(MeasureAsync(2), MeasureAsync(3));
		ApiRequestTimingScope.Current.ShouldBeSameAs(outer);
		outer.CommandCount.ShouldBe(0);
	}

	[Theory]
	[InlineData("invalid")]
	[InlineData("NaN")]
	[InlineData("-1")]
	public async Task Invalid_Threshold_Should_Not_Break_Api_Responses(string threshold)
	{
		var logger = new RecordingLogger();
		using var server = CreateServer(logger, context => context.Response.WriteAsync("ok"), threshold);
		using var client = server.CreateClient();
		using var response = await client.GetAsync("/api/test");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		logger.Messages.ShouldBeEmpty();
	}

	private static TestServer CreateServer(RecordingLogger logger, RequestDelegate handler, string threshold = "0",
		bool includePhases = false, bool denyBeforeEndpoint = false) => new(
		new WebHostBuilder()
			.ConfigureAppConfiguration(builder => builder.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["PerformanceDiagnostics:SlowRequestMilliseconds"] = threshold,
				["PerformanceDiagnostics:IncludeRequestPhases"] = includePhases.ToString()
			}))
			.ConfigureServices(services => services.AddSingleton<ILogger<ApiRequestTimingMiddleware>>(logger))
			.Configure(app =>
			{
				app.UseMiddleware<ApiRequestTimingMiddleware>();
				ApiRequestTimingCheckpoints.BeforeAuth(app);
				if (denyBeforeEndpoint)
				{
					app.Run(context =>
					{
						context.Response.StatusCode = StatusCodes.Status403Forbidden;
						return context.Response.WriteAsync("denied");
					});
				}
				ApiRequestTimingCheckpoints.AfterAuth(app);
				ApiRequestTimingCheckpoints.BeforeEndpoint(app);
				app.Run(handler);
			}));

	private sealed class TimingDbContext(DbContextOptions<TimingDbContext> options) : DbContext(options);
	private sealed class RecordingLogger : ILogger<ApiRequestTimingMiddleware>
	{
		public List<string> Messages { get; } = [];
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel logLevel) => true;
		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
			Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
	}
}

[ApiController]
public sealed class PayrollMvcTimingTestController : ControllerBase
{
	public PayrollMvcTimingTestController() => PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.ControllerActivated);

	[HttpGet("/api/payroll/run/previews/current")]
	[HttpGet("/api/timing-test")]
	public IActionResult Get([FromQuery] string month)
	{
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.ActionStarted);
		return Content(month);
	}
}
