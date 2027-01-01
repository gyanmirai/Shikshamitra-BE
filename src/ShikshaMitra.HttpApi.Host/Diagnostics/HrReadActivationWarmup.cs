using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Common;
using ShikshaMitra.Controllers.HostTenants;
using ShikshaMitra.Controllers.HR.AttendanceAndLeaves;
using ShikshaMitra.Employees;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.ConcessionType;
using ShikshaMitra.Finance.Fees.Settings.ConcessionType.Dtos;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Dashboard;
using ShikshaMitra.Library.Members;
using ShikshaMitra.HttpApi.Controllers.Finance.Fees.Settings;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Settings;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.FeatureManagement;
using Volo.Abp.FeatureManagement.EntityFrameworkCore;
using Volo.Abp.Features;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.PermissionManagement.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.Diagnostics;

/// <summary>Prepares process metadata without opening a connection or running a school operation.</summary>
public sealed class HrReadActivationWarmup(
	IServiceScopeFactory scopes, ILogger<HrReadActivationWarmup> logger,
	AttendanceRegisterModelChoice registerModel, IHostApplicationLifetime lifetime) : BackgroundService
{
	private readonly Lock _startLock = new();
	private readonly TaskCompletionSource _admissionMetadataReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public Task AdmissionMetadataReady => _admissionMetadataReady.Task;

	// ABP starts preparation before module initialization. The host later starts and
	// monitors the same singleton, including when preparation has already finished.
	public override Task StartAsync(CancellationToken cancellationToken)
	{
		lock (_startLock)
			return ExecuteTask == null ? base.StartAsync(cancellationToken) : Task.CompletedTask;
	}

	protected override Task ExecuteAsync(CancellationToken stoppingToken)
	{
		// Model construction and service activation are synchronous. Use separate scopes and
		// let the host track preparation without delaying unrelated requests or health checks.
		var models = Task.Run(() => PrepareEntryModelsAsync(stoppingToken), stoppingToken);
		// The host gives the regular context an independent model source on multi-core
		// machines. Its synchronous model build must not occupy a request worker.
		if (Environment.ProcessorCount == 1)
			return Task.WhenAll(PrepareAfterStartAsync(stoppingToken), PrepareServicesAsync(models, stoppingToken));

		// The register has its own model source. It can translate its plans while
		// the regular model is building, independently of salary editor preparation.
		var regular = PrepareModelAsync(PrepareRegularModelAsync, stoppingToken);
		var register = PrepareModelAsync(PrepareRegisterAsync, stoppingToken);
		return Task.WhenAll(register, PrepareAfterStartAsync(stoppingToken),
			PrepareServicesAsync(Task.WhenAll(models, regular), stoppingToken));
	}

	private static Task PrepareModelAsync(Func<CancellationToken, Task> prepare, CancellationToken token) =>
		Task.Factory.StartNew(() => prepare(token), token,
			TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();

	private async Task PrepareServicesAsync(Task models, CancellationToken token)
	{
		try
		{
			// Proxy generation is shared across scopes. Keep a single activation sequence
			// so reports and admissions cannot both compete with school entry.
			await PrepareEntryServicesAsync(token);
			await models;
			await PrepareAsync<IPayrollPreviewRunAppService>("Run Payroll", token);
			await PrepareAsync<IHrReportingWorkspaceAppService>("Report workspace", token);
			await PrepareAsync<IHrTableExportAppService>("Table export", token);

			// Prepare only metadata and scoped dependency activation. No admission operation,
			// tenant lookup or permission check runs in the startup scope.
			await PrepareAsync<IAdmissionInquiryAppService>("Admission inquiry service", token);
			await PrepareAsync<AdmissionInquirySiblingMatchService>("Admission sibling matching", token);
			await PrepareAsync<IAdmissionApplicationAppService>("Admission application service", token);
			await PrepareAsync<AdmissionPipelineReadService>("Admission pipeline service", token);
			await PrepareAsync<AdmissionApplicationLifecycleService>("Admission application start", token);
			await PrepareAsync<AdmissionOfferingConfigurationUsageService>("Admission offering usage", token);
			await PrepareAsync<AdmissionEffectiveFormResolver>("Admission form snapshot", token);
			await PrepareAsync<StudentRecordAdmissionReturnService>("Admission return handoff", token);
		}
		finally
		{
			_admissionMetadataReady.TrySetResult();
		}

		// Prepare Finance service activation and request metadata in disposable scopes.
		// Actual tenant checks, document validation and audited writes remain request-local.
		await PrepareAsync<IConcessionTypeAppService>("Concession types", token);
		await PrepareAsync<FinanceAuditWriter>("Finance audit writer", token);
		await PrepareInScopeAsync("Concession type request metadata", token, services =>
		{
			var metadata = services.GetRequiredService<IModelMetadataProvider>();
			_ = metadata.GetMetadataForType(typeof(ConcessionTypeStatusUpdateRequest)).Properties;
			_ = services.GetService<IValidator<ConcessionTypeStatusUpdateRequest>>();
			// MVC caches the controller factory, action executor and parameter binders when
			// it builds an invoker. Prepare the two cold routes without invoking an action.
			var invokers = services.GetRequiredService<IActionInvokerFactory>();
			var descriptors = services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items;
			foreach (var action in descriptors.OfType<ControllerActionDescriptor>()
				.Where(action => action.ControllerTypeInfo.AsType() == typeof(ConcessionTypeController) &&
					(action.MethodInfo.Name is nameof(ConcessionTypeController.CreateAsync) or nameof(ConcessionTypeController.GetListAsync))))
			{
				PrepareInvoker(services, invokers, action, action.MethodInfo.Name == nameof(ConcessionTypeController.CreateAsync)
					? HttpMethods.Post : HttpMethods.Get);
			}
			// Initialize the configured JSON converters and pure DTO validation with a
			// synthetic document definition. No service operation or tenant read occurs.
			var jsonOptions = services.GetRequiredService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value.JsonSerializerOptions;
			var sample = new ConcessionTypeRequest
			{
				Name = "Preparation",
				Documents = [new ConcessionTypeDocumentDto
				{
					DocumentName = "Sample document",
					MaxFileSizeBytes = 1024,
					IsRequired = true,
					AcceptedFormats = [DocumentType.Pdf]
				}]
			};
			var payload = JsonSerializer.SerializeToUtf8Bytes(sample, jsonOptions);
			var parsed = JsonSerializer.Deserialize<ConcessionTypeRequest>(payload, jsonOptions);
			if (parsed != null)
				_ = services.GetService<IValidator<ConcessionTypeRequest>>()?.Validate(parsed);
			return Task.CompletedTask;
		});
		await PrepareInScopeAsync("Concession type query plans", token, async services =>
		{
			var db = services.GetRequiredService<ShikshaMitraDbContext>();
			await ConcessionTypeAppService.PrepareCreatePlanAsync(db.Set<AcademicYear>().AsTracking(),
				db.Set<ConcessionType>().AsTracking(), token);
			await ConcessionTypeAppService.PrepareListPlansAsync(db.Set<ConcessionType>().AsTracking(),
				db.Set<ConcessionRequest>().AsTracking(), token);
		});
		// First-use controller activation is expensive for Payment Term. Resolve its
		// service in the same disposable background sequence, after admission readiness.
		await PrepareAsync<IPaymentTermAppService>("Payment terms", token);
		await PrepareInScopeAsync("Payment term list plans", token, services =>
		{
			var db = services.GetRequiredService<ShikshaMitraDbContext>();
			return PaymentTermAppService.PrepareListPlansAsync(db.Set<PaymentTerm>().AsTracking(),
				db.Set<FeeStructure>().AsTracking(), db.Set<Standard>().AsTracking(), token);
		});
		await PrepareAsync<IFeeStructureMetadataAppService>("Fee structure metadata", token);
		await PrepareAsync<IFeeStructureAppService>("Fee structures", token);
		await PrepareAsync<IRepository<FeeStructureClassDefault, Guid>>("Fee structure class default repository", token);
		await PrepareInScopeAsync("Fee structure action metadata", token, services =>
		{
			var metadata = services.GetRequiredService<IModelMetadataProvider>();
			var binderFactory = services.GetRequiredService<IModelBinderFactory>();
			var jsonOptions = services.GetRequiredService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value.JsonSerializerOptions;
			var actions = services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
				.OfType<ControllerActionDescriptor>().Where(action => action.ControllerTypeInfo.AsType() == typeof(FeeStructureController) ||
					action.ControllerTypeInfo.AsType() == typeof(FeeStructureMetadataController));
			foreach (var action in actions)
			{
				foreach (var parameter in action.Parameters.OfType<ControllerParameterDescriptor>())
				{
					var parameterMetadata = metadata is ModelMetadataProvider provider
						? provider.GetMetadataForParameter(parameter.ParameterInfo)
						: metadata.GetMetadataForType(parameter.ParameterType);
					_ = binderFactory.CreateBinder(new ModelBinderFactoryContext
					{
						Metadata = parameterMetadata, BindingInfo = parameter.BindingInfo, CacheToken = parameter
					});
					if (parameter.BindingInfo?.BindingSource == BindingSource.Body)
					{
						_ = parameterMetadata.Properties;
						_ = services.GetService(typeof(IValidator<>).MakeGenericType(parameter.ParameterType));
						_ = jsonOptions.GetTypeInfo(parameter.ParameterType);
					}
				}
				var responseType = action.MethodInfo.ReturnType;
				if (responseType.IsGenericType && responseType.GetGenericTypeDefinition() == typeof(Task<>))
					_ = jsonOptions.GetTypeInfo(responseType.GetGenericArguments()[0]);
			}
			return Task.CompletedTask;
		});
		await PrepareInScopeAsync("Fee structure read plans", token, async services =>
		{
			var db = services.GetRequiredService<ShikshaMitraDbContext>();
			await FeeStructureMetadataAppService.PrepareListPlansAsync(db.Set<FeeStructureMetadata>().AsTracking(),
				db.Set<Standard>().AsTracking(), db.Set<FeeStructure>().AsTracking(), token);
			await FeeStructureAppService.PrepareSummaryPlanAsync(db.Set<FeeStructure>().AsTracking(), db.Set<Standard>().AsTracking(),
				db.Set<FeeStructureClassDefault>().AsTracking(), token);
			// Read-only units of work can use no-tracking queries, which have their own EF query cache entries.
			await FeeStructureAppService.PrepareSummaryPlanAsync(db.Set<FeeStructure>().AsNoTracking(), db.Set<Standard>().AsNoTracking(),
				db.Set<FeeStructureClassDefault>().AsNoTracking(), token);
		});
		if (Environment.ProcessorCount == 1) await PrepareStaffServicesAsync(token);
	}

	private async Task PrepareStaffServicesAsync(CancellationToken token)
	{
		// The editor starts salary history and activation together, then loads the
		// statutory profile. Generate proxy types without employee or permission reads.
		await PrepareAsync<ICompensationRevisionAppService>("Salary history", token);
		await PrepareAsync<IEmployeeStatusAppService>("Activation readiness", token);
		await PrepareAsync<SalaryTemplateEsiContextResolver>("Salary ESIC context", token);
		await PrepareAsync<IEsiPolicyAppService>("ESIC options", token);
		await PrepareAsync<IEmployeeStatutoryProfileAppService>("Statutory profile", token);
		await PrepareAsync<IPfCoverageAppService>("PF coverage", token);
		await PrepareAsync<IProvidentFundAppService>("PF rules", token);
		await PrepareAsync<IEmployeeProfileAppService>("Staff profile", token);
		await PrepareAsync<ISalaryTemplateAppService>("Salary templates", token);
		await PrepareInScopeAsync("Salary response metadata", token, services =>
		{
			// Prepare MVC's response contracts without resolving an employee or invoking an action.
			var json = services.GetRequiredService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value.JsonSerializerOptions;
			_ = JsonSerializer.SerializeToUtf8Bytes(new EmployeeDetails(), json);
			_ = json.GetTypeInfo(typeof(EmployeeActivationReadinessResponse));
			_ = json.GetTypeInfo(typeof(CompensationRevisionListDto));
			_ = json.GetTypeInfo(typeof(SalaryTemplateListDto));
			_ = json.GetTypeInfo(typeof(EsiPolicyDto));
			return Task.CompletedTask;
		});
		// Configuration precedes the parallel rule and staff attention queries.
		await PrepareAsync<IEsiConfigurationAppService>("ESIC configuration", token);
		await PrepareAsync<IEsiStatutoryAppService>("ESIC rule and impact", token);
		await PrepareAsync<ITakeAttendanceAppService>("Manual attendance", token);
	}

	private async Task PrepareAfterStartAsync(CancellationToken token)
	{
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
		await started.Task.WaitAsync(token);
		if (Environment.ProcessorCount > 1)
			await PrepareInScopeAsync("School entry actions", token, PrepareSchoolActionsAsync);
		await PrepareSalaryAsync(token);
		if (Environment.ProcessorCount == 1) await PrepareRegisterAsync(token);
	}

	private static Task PrepareSchoolActionsAsync(IServiceProvider services)
	{
		// Only build MVC metadata once routes are available. Never invoke a filter or action.
		var invokers = services.GetRequiredService<IActionInvokerFactory>();
		var actions = services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items;
		foreach (var action in actions.OfType<ControllerActionDescriptor>())
		{
			var controller = action.ControllerTypeInfo.AsType();
			var method = action.MethodInfo.Name;
			if ((controller == typeof(HostSessionController) && method == nameof(HostSessionController.GetAsync)) ||
				(controller == typeof(AcademicYearAppService) && method == nameof(AcademicYearAppService.GetListAsync)) ||
				(controller == typeof(UserScopeAppService) && method == nameof(UserScopeAppService.GetUserScopeHierarchyAsync)) ||
				(controller == typeof(AttendanceRegisterController) && method == nameof(AttendanceRegisterController.GetGroupedAsync)))
				PrepareInvoker(services, invokers, action, HttpMethods.Get);
		}
		return Task.CompletedTask;
	}

	private static void PrepareInvoker(IServiceProvider services, IActionInvokerFactory invokers,
		ControllerActionDescriptor action, string method)
	{
		var http = new DefaultHttpContext { RequestServices = services };
		http.Request.Method = method;
		var route = new RouteData();
		foreach (var value in action.RouteValues) route.Values[value.Key] = value.Value;
		_ = invokers.CreateInvoker(new ActionContext(http, route, action));
	}

	private Task PrepareSalaryAsync(CancellationToken token) =>
		PrepareInScopeAsync("Salary editor model", token, async services =>
		{
			using var read = SalaryEditorRead.Begin(services.GetRequiredService<IUnitOfWorkManager>());
			var context = read.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();
			_ = context.Model.GetRelationalModel();
			try
			{
				if (Environment.ProcessorCount == 1) return;
				// Stored snapshots and ESIC settings use the default serializer.
				// Prepare types only, without reading a snapshot.
				var json = JsonSerializerOptions.Default;
				_ = json.GetTypeInfo(typeof(SalaryTemplateCalculationDto));
				_ = json.GetTypeInfo(typeof(List<SalaryRuleOverrideDto>));
				_ = json.GetTypeInfo(typeof(EsiCalculationSettings));
				_ = json.GetTypeInfo(typeof(Dictionary<Guid, StatutoryWageTreatment>));
				await EfCoreEmployeeRepository.PrepareAccessAsync(context, Guid.Empty, token);
				await EfCorePayrollCompensationReadStore.PrepareAsync(context, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], token);
				await EfCorePayrollStatutoryReadStore.PrepareAsync(context, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], token);
				await EfCoreSalaryTemplateReadStore.PrepareActiveAsync(context, token);
				await SchoolReadPlans.CompileAsync(EmployeeProfileProjection.ById(context.Set<Employee>().AsNoTracking(), Guid.Empty), token);
			}
			finally
			{
				await read.CompleteAsync(token);
			}
		});

	private async Task PrepareRegisterAsync(CancellationToken token)
	{
		if (!registerModel.MayUseSummary) return;
		await PrepareInScopeAsync("Attendance summary model", token, async services =>
		{
			using var read = AttendanceSummaryRead.Begin(services.GetRequiredService<IUnitOfWorkManager>());
			var context = read.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();
			var model = context.Model;
			token.ThrowIfCancellationRequested();
			_ = model.GetRelationalModel();
			// The read-only metadata unit has no writes. Close it even if optional translation fails.
			try
			{
				if (Environment.ProcessorCount > 1) await SchoolReadPlans.PrepareGroupsAsync(context, token);
				if (Environment.ProcessorCount > 1 && registerModel.MayUseSummary)
					await AttendanceSummaryPlans.PrepareAsync(context, token);
			}
			finally
			{
				await read.CompleteAsync(token);
			}
		});
	}

	private async Task PrepareEntryModelsAsync(CancellationToken token)
	{
		// The entry contexts share one model source. Startup reads settings first.
		await PrepareAsync<SettingManagementDbContext>("Settings model", token, static context => _ = context.Model);
		// School and account checks precede the endpoint and can overlap the main model build.
		await PrepareEntryModelAsync<AccessReadDbContext>("Access model", token, SchoolReadPlans.PrepareAsync);
		await PrepareEntryModelAsync<AuthenticationDbContext>("Authentication model", token, SchoolReadPlans.PrepareAsync);
		await PrepareEntryModelAsync<EmployeeDirectoryDbContext>("Directory model", token, SchoolReadPlans.PrepareAsync);
		// Client validation and the audit write after a grant both need mappings.
		await PrepareAsync<OpenIddictDbContext>("OpenIddict model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<AbpAuditLoggingDbContext>("Audit model", token, static context => _ = context.Model.GetRelationalModel());
		// A grant builds the module mask from live permissions. Leave all provider
		// and grant reads to the request.
		await PrepareAsync<PermissionManagementDbContext>("Permission model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<FeatureManagementDbContext>("Feature model", token, static context => _ = context.Model.GetRelationalModel());
		if (Environment.ProcessorCount == 1) await PrepareRegularModelAsync(token);
	}

	private Task PrepareRegularModelAsync(CancellationToken token) =>
		PrepareInScopeAsync("EF model", token, async services =>
		{
			var context = services.GetRequiredService<ShikshaMitraDbContext>();
			// The header can block four workers on EF's model lock while the editor
			// starts five independent reads and loads preferences. Let those workers
			// run immediately after listening, only until the regular model is ready.
			const int firstVisitWorkers = 10;
			var previous = 0;
			try
			{
				using var started = lifetime.ApplicationStarted.Register(() =>
				{
					ThreadPool.GetMinThreads(out var workers, out var io);
					if (Environment.ProcessorCount > 1 && workers == Environment.ProcessorCount &&
						workers < firstVisitWorkers && ThreadPool.SetMinThreads(firstVisitWorkers, io))
						previous = workers;
				});
				var model = context.Model;
				token.ThrowIfCancellationRequested();
				_ = model.GetRelationalModel();
				registerModel.RegularModelReady();
			}
			finally
			{
				ThreadPool.GetMinThreads(out var workers, out var io);
				if (previous > 0 && workers == firstVisitWorkers) ThreadPool.SetMinThreads(previous, io);
			}
			if (Environment.ProcessorCount > 1)
			{
				await EfCorePayrollStatutoryReadStore.PrepareAsync(context, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], token);
				await EfCorePayrollCompensationReadStore.PrepareAsync(context, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], token);
			}
		});

	// Use the same disposable scope as the model. Only prepare asynchronous reads on multi-core hosts.
	private Task PrepareEntryModelAsync<T>(string name, CancellationToken token, Func<T, CancellationToken, ValueTask> prepare)
		where T : DbContext => PrepareInScopeAsync(name, token, async services =>
		{
			var db = services.GetRequiredService<T>();
			_ = db.Model.GetRelationalModel();
			if (Environment.ProcessorCount > 1) await prepare(db, token);
		});

	private async Task PrepareEntryServicesAsync(CancellationToken token)
	{
		// Prepare only the proxies needed for school access. The request still
		// evaluates the current permissions and feature values in its own scope.
		if (Environment.ProcessorCount > 1)
		{
			await PrepareAsync<IFeatureValueRepository>("Feature values", token);
			await PrepareAsync<IHostSessionAppService>("Session context", token);
			// Generate the configured provider proxies in a disposable scope. Leave
			// the live managers' lazy provider lists and all access reads to requests.
			await PrepareAsync<IFeatureChecker>("Feature checker", token);
			await PrepareInScopeAsync("Access providers", token, services =>
			{
				foreach (var type in services.GetRequiredService<IOptions<AbpFeatureOptions>>().Value.ValueProviders)
					_ = services.GetRequiredService(type);
				foreach (var type in services.GetRequiredService<IOptions<AbpPermissionOptions>>().Value.ValueProviders)
					_ = services.GetRequiredService(type);
				return Task.CompletedTask;
			});
		}

		// MVC uses the concrete services for conventional routes. Library controllers
		// use the intercepted interfaces. Resolve exactly those registrations.
		await PrepareAsync<AcademicYearAppService>("Academic years", token);
		await PrepareAsync<UserScopeAppService>("User scope", token);
		// A direct register visit follows these three checks immediately.
		await PrepareAsync<IAttendanceRegisterAppService>("Attendance register", token);
		if (Environment.ProcessorCount > 1)
		{
			await PrepareAsync<HrEmployeeScopedQueryBuilder>("Staff scope", token);
			// These requests overlap the first register on every direct visit.
			await PrepareAsync<ISchoolIdentityAppService>("School branding", token);
			await PrepareAsync<ITenantAppService>("School details", token);
			await PrepareAsync<IToastPreferencesAppService>("Preferences", token);
		}
		await PrepareAsync<ILibraryDashboardAppService>("Library dashboard", token);
		await PrepareAsync<IBookAppService>("Library books", token);
		await PrepareAsync<ILibraryMemberAppService>("Library members", token);

		if (Environment.ProcessorCount > 1)
		{
			await PrepareStaffServicesAsync(token);
			await PrepareAsync<AttendanceRegisterTimingReader>("Attendance timing", token);
			await PrepareAsync<AttendanceCaptureModeReadLookupReader>("Attendance capture", token);
		}
		await PrepareAsync<IEmployeeSearchAppService>("Staff directory", token);

		if (Environment.ProcessorCount == 1) await PrepareAsync<ISchoolIdentityAppService>("School branding", token);
		await PrepareAsync<IAppraisalAppService>("Appraisal deadlines", token);
		await PrepareAsync<INotificationInboxAppService>("Inbox", token);
	}

	private Task PrepareAsync<T>(string name, CancellationToken cancellationToken, Action<T>? prepare = null)
		where T : class => PrepareInScopeAsync(name, cancellationToken, services =>
		{
			var service = services.GetRequiredService<T>();
			prepare?.Invoke(service);
			return Task.CompletedTask;
		});

	private async Task PrepareInScopeAsync(string name, CancellationToken cancellationToken, Func<IServiceProvider, Task> prepare)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var timer = Stopwatch.StartNew();
		try
		{
			await using var scope = scopes.CreateAsyncScope();
			await prepare(scope.ServiceProvider);
		}
		catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
		{
			logger.LogWarning("{ServiceName} warmup failed after {ElapsedMs} ms ({ExceptionType}).",
				name, timer.ElapsedMilliseconds, exception.GetType().Name);
			return;
		}

		logger.LogInformation("{ServiceName} warmed in {ElapsedMs} ms.", name, timer.ElapsedMilliseconds);
	}
}
