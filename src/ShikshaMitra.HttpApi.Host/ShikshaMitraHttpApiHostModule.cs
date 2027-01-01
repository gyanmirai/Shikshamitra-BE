using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.OpenApi;
using OpenIddict.Validation.AspNetCore;
using QuestPDF.Infrastructure;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Common.Middleware;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Extensions;
using ShikshaMitra.HealthChecks;
using ShikshaMitra.MultiTenancy;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.Security;
using ShikshaMitra.Settings;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using System;
using Volo.Abp.BackgroundWorkers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using System.Threading.RateLimiting;
using Volo.Abp;
using Volo.Abp.Account;
using Volo.Abp.Account.Web;
using Volo.Abp.AspNetCore.ExceptionHandling;
using Volo.Abp.AspNetCore.MultiTenancy;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.AspNetCore.Mvc.UI.Bundling;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite.Bundling;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.Shared;
using Volo.Abp.AspNetCore.Serilog;
using Volo.Abp.Auditing;
using Volo.Abp.Autofac;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Modularity;
using Volo.Abp.OpenIddict;
using Volo.Abp.Security.Claims;
using Volo.Abp.Swashbuckle;
using Volo.Abp.UI.Navigation.Urls;
using Volo.Abp.VirtualFileSystem;

namespace ShikshaMitra;

[DependsOn(
	typeof(ShikshaMitraHttpApiModule),
	typeof(AbpAutofacModule),
	typeof(AbpAspNetCoreMultiTenancyModule),
	typeof(ShikshaMitraApplicationModule),
	typeof(ShikshaMitraEntityFrameworkCoreModule),
	typeof(AbpAspNetCoreMvcUiLeptonXLiteThemeModule),
	typeof(AbpAccountWebOpenIddictModule),
	typeof(AbpAspNetCoreSerilogModule),
	typeof(AbpSwashbuckleModule),
	typeof(AbpAspNetCoreMvcModule)
)]
public class ShikshaMitraHttpApiHostModule : AbpModule
{
	public override void PreConfigureServices(ServiceConfigurationContext context)
	{
		var hostingEnvironment = context.Services.GetHostingEnvironment();
		var configuration = context.Services.GetConfiguration();

		PreConfigure<OpenIddictBuilder>(builder =>
		{
			builder.AddValidation(options =>
			{
				options.AddAudiences("ShikshaMitra");
				options.UseLocalServer();
				options.UseAspNetCore();
			});
		});

		PreConfigure<AbpOpenIddictAspNetCoreOptions>(options => options.AddDevelopmentEncryptionAndSigningCertificate = false);
		PreConfigure<OpenIddictServerBuilder>(builder =>
		{
			builder.AddEncryptionCertificate(
				GetEncryptionCertificate(hostingEnvironment, context.Services.GetConfiguration()));
			builder.AddSigningCertificate(
				GetSigningCertificate(hostingEnvironment, context.Services.GetConfiguration()));
			builder.SetIssuer(new Uri(configuration["AuthServer:Authority"]!));

			if (
				hostingEnvironment.IsDevelopment() &&
				configuration.GetValue<bool>("AuthServer:DisableTransportSecurityRequirement")
			)
			{
				builder.UseAspNetCore().DisableTransportSecurityRequirement();
			}
		});

	}

	public override void ConfigureServices(ServiceConfigurationContext context)
	{
		var configuration = context.Services.GetConfiguration();
		var hostingEnvironment = context.Services.GetHostingEnvironment();
		var services = context.Services;
		services.PostConfigure<AbpDbConnectionOptions>(DefaultDatabasePool.Configure);
		services.DisableAbpClassInterceptors(new NamedTypeSelector(
			"NonVirtualApplicationServices", ApplicationServiceProxies.CanSkipClassProxy));
        Configure<AbpBackgroundWorkerOptions>(options => options.IsEnabled = configuration.GetValue<bool>("BackgroundWorkers:IsEnabled", true));
        Configure<Volo.Abp.BackgroundJobs.AbpBackgroundJobOptions>(options => options.IsJobExecutionEnabled = configuration.GetValue<bool>("BackgroundJobs:IsJobExecutionEnabled", true));
		Configure<Volo.Abp.BackgroundJobs.AbpBackgroundJobWorkerOptions>(options =>
			options.AddDedicatedWorker("ShikshaMitra:AnnouncementEmail", typeof(Application.Communication.AnnouncementEmailDeliveryArgs),
				typeof(Application.Communication.AnnouncementEmailBatchArgs)));
		Configure<AbpAuditingOptions>(options =>
		{
			options.Contributors.Add(new Diagnostics.PublicEmployeeApplicationLogProtection());
			options.AlwaysLogSelectors.Add(Diagnostics.DocumentAccessAudit.ShouldSaveAsync);
			options.Contributors.Add(new Diagnostics.DocumentAccessAudit());
		});
		Configure<Volo.Abp.OpenIddict.AbpOpenIddictClaimsPrincipalOptions>(options =>
			options.ClaimsPrincipalHandlers.Add<ShikshaMitra.Controllers.StudentPortalSessionClaimsHandler>());
		services.AddHttpClient();
		services.AddHttpClient(WhatsAppProviderClient.HttpClientName)
			.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
			.RemoveAllLoggers();
		services.AddHostedService<ShikshaMitra.Diagnostics.ApiRequestTimingObserver>();
		services.AddSingleton<ShikshaMitra.Middleware.AttendanceDeviceAdmission>();
		// EF serializes initial model construction within a model source. Use a distinct
		// provider for the regular context so school entry and HR can build independently.
		if (Environment.ProcessorCount > 1)
			Configure<AbpDbContextOptions>(options => options.PreConfigure<ShikshaMitraDbContext>(context =>
				context.DbContextOptions.ReplaceService<IModelSource, ApplicationModelSource>()));
		services.AddSingleton<HrReadActivationWarmup>();
		services.AddHostedService(provider => provider.GetRequiredService<HrReadActivationWarmup>());
		services.AddSingleton<HttpPipelinePreparation>();
		services.AddHostedService(provider => provider.GetRequiredService<HttpPipelinePreparation>());
		services.AddHostedService<HrReportingWakeupWorker>();
		services.AddAttendanceMailQueue(configuration);
		services.AddRateLimiter(options =>
		{
			options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
			options.AddPolicy("public-admission-registration", context =>
				RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
					_ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
			options.AddPolicy("public-admission-inquiry", context =>
				RateLimitPartition.GetFixedWindowLimiter(
					context.Request.RouteValues["token"]?.ToString() ?? "unknown",
					_ => new FixedWindowRateLimiterOptions
					{
						PermitLimit = 120,
						Window = TimeSpan.FromMinutes(1),
						QueueLimit = 0
					}));
			options.AddPolicy("public-admission-inquiry-read", context =>
				RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
					_ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
			// Keep the link-wide submission budget and independently limit each visitor across links.
			options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
				context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == "public-admission-inquiry"
					? RateLimitPartition.GetFixedWindowLimiter($"visitor:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
						_ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
					: RateLimitPartition.GetNoLimiter("other-endpoints"));
		});
		services.AddHostedService<StagingDatabaseMigrationHostedService>();

		if (hostingEnvironment.IsDevelopment() && configuration.GetValue<bool>("DevAutoAuth:Enabled"))
		{
			// DevAutoAuthMiddleware uses this named client to call the local OpenIddict token
			// endpoint, which may use a self-signed certificate in development.
			services.AddHttpClient("DevAutoAuth")
				.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
				{
					ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
				});
		}

		ConfigureAuthentication(context);
		Configure<AbpAspNetCoreMultiTenancyOptions>(InactiveTenantResponse.Configure);
		ConfigureBundles();
		ConfigureUrls(configuration);
		ConfigureConventionalControllers();
		ConfigureVirtualFileSystem(context);
		ConfigureCors(context, configuration, hostingEnvironment);

		ConfigureFormOptions(context, configuration);
		services.AddSingleton<ClamUploadScanner>();
		services.AddTransient<UploadScanFilter>();
		services.AddOptions<MvcOptions>().Configure<IHostEnvironment, IConfiguration>((options, env, settings) =>
		{
			if (!env.IsDevelopment() || settings.GetValue<bool>("UploadScanning:EnableInDevelopment"))
				options.Filters.AddService<UploadScanFilter>();
		});

		ConfigureSwaggerServices(context, configuration);

		ConfigureExceptionHandling(context, hostingEnvironment);
		services.AddHealthChecks()
			.AddCheck<PayrollSnapshotSchemaHealthCheck>("payroll_snapshot_schema");
	}

	private void ConfigureFormOptions(ServiceConfigurationContext context, IConfiguration configuration)
	{
		// Missing or zero config yields 0 for MultipartBodyLengthLimit, which rejects every multipart request
		// ("Multipart body length limit 0 exceeded"). Default matches ASP.NET Core when FormOptions is not overridden.
		const long defaultMultipartLimit = 128L * 1024 * 1024;
		const int defaultMemoryBufferThreshold = 64 * 1024;

		context.Services.Configure<FormOptions>(options =>
		{
			var multipartLimit = configuration.GetValue<long?>("FormOptions:MultipartBodyLengthLimit");
			options.MultipartBodyLengthLimit = multipartLimit is > 0 ? multipartLimit.Value : defaultMultipartLimit;

			var memoryThreshold = configuration.GetValue<int?>("FormOptions:MemoryBufferThreshold");
			options.MemoryBufferThreshold = memoryThreshold is > 0 ? memoryThreshold.Value : defaultMemoryBufferThreshold;
		});
	}

	private void ConfigureExceptionHandling(ServiceConfigurationContext context, IHostEnvironment environment)
	{
		Configure<AbpExceptionHttpStatusCodeOptions>(options =>
		{
			options.Map("Volo.Abp.Authorization.AbpAuthorizationException", HttpStatusCode.Forbidden);
			options.Map("Volo.Abp.Validation.AbpValidationException", HttpStatusCode.BadRequest);
		});

		Configure<AbpExceptionHandlingOptions>(options =>
		{
			// SECURITY: Show detailed error messages and stack traces only in development
			// In production, this prevents exposing internal implementation details and potential vulnerabilities
			options.SendExceptionsDetailsToClients = environment.IsDevelopment();
			options.SendStackTraceToClients = environment.IsDevelopment();
		});
	}

	private void ConfigureAuthentication(ServiceConfigurationContext context)
	{

		context.Services.ForwardIdentityAuthenticationForBearer(OpenIddictValidationAspNetCoreDefaults
			.AuthenticationScheme);
		context.Services.Configure<AbpClaimsPrincipalFactoryOptions>(options =>
		{
			options.IsDynamicClaimsEnabled = true;
		});
		context.Services.PostConfigure<AbpClaimsPrincipalFactoryOptions>(
			ShikshaMitra.OpenIddict.SchoolDynamicClaimsContributor.Configure);

		context.Services.AddControllers(options =>
		{
			options.Filters.Add(new IgnoreAntiforgeryTokenAttribute());
			options.Filters.AddService<ApiProblemDetailsResultFilter>();
			options.Filters.AddService<ShikshaMitra.Middleware.AttendanceDeviceAdmission>(int.MaxValue);
		});

		context.Services.Configure<ApiBehaviorOptions>(options =>
		{
			options.InvalidModelStateResponseFactory = actionContext =>
			{
				var errors = actionContext.ModelState
					.Where(kvp => kvp.Value?.Errors.Count > 0)
					.ToDictionary(
						kvp => kvp.Key,
						kvp => kvp.Value!.Errors
							.Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "The input was not valid." : e.ErrorMessage)
							.ToArray(),
						StringComparer.OrdinalIgnoreCase);

				var problemDetails = new ValidationProblemDetails(actionContext.ModelState)
				{
					Status = StatusCodes.Status400BadRequest,
					Title = "Validation failed",
					Type = "https://httpstatuses.com/400",
					Detail = "One or more validation errors occurred.",
					Instance = actionContext.HttpContext.Request.Path
				};

				problemDetails.Extensions["errorCode"] = "VALIDATION_ERROR";
				problemDetails.Extensions["errors"] = errors;

				return new BadRequestObjectResult(problemDetails)
				{
					ContentTypes = { "application/problem+json" }
				};
			};
		});
	}

	private void ConfigureBundles()
	{
		Configure<AbpBundlingOptions>(options =>
		{
			options.StyleBundles.Configure(
				LeptonXLiteThemeBundles.Styles.Global,
				bundle => bundle.AddFiles("/global-styles.css")
			);
		});
	}

	private void ConfigureUrls(IConfiguration configuration)
	{
		Configure<AppUrlOptions>(options =>
		{
			options.Applications["MVC"].RootUrl = configuration["App:SelfUrl"];
			options.RedirectAllowedUrls.AddRange(configuration["App:RedirectAllowedUrls"]?.Split(',') ??
												 Array.Empty<string>());

			options.Applications["Angular"].RootUrl = configuration["App:ClientUrl"];
			options.Applications["Angular"].Urls[AccountUrlNames.PasswordReset] = "account/reset-password";

			options.Applications["shikshamitra-nextjs"].RootUrl = configuration["App:ClientUrl"];
			options.Applications["shikshamitra-nextjs"].Urls[AccountUrlNames.PasswordReset] = "account/reset-password";
		});
	}

	private void ConfigureVirtualFileSystem(ServiceConfigurationContext context)
	{
		var hostingEnvironment = context.Services.GetHostingEnvironment();

		if (hostingEnvironment.IsDevelopment())
		{
			Configure<AbpVirtualFileSystemOptions>(options =>
			{
				options.FileSets.ReplaceEmbeddedByPhysical<ShikshaMitraDomainSharedModule>(
					Path.Combine(hostingEnvironment.ContentRootPath,
						$"..{Path.DirectorySeparatorChar}ShikshaMitra.Domain.Shared"));
				options.FileSets.ReplaceEmbeddedByPhysical<ShikshaMitraDomainModule>(
					Path.Combine(hostingEnvironment.ContentRootPath,
						$"..{Path.DirectorySeparatorChar}ShikshaMitra.Domain"));
				options.FileSets.ReplaceEmbeddedByPhysical<ShikshaMitraApplicationContractsModule>(
					Path.Combine(hostingEnvironment.ContentRootPath,
						$"..{Path.DirectorySeparatorChar}ShikshaMitra.Application.Contracts"));
				options.FileSets.ReplaceEmbeddedByPhysical<ShikshaMitraApplicationModule>(
					Path.Combine(hostingEnvironment.ContentRootPath,
						$"..{Path.DirectorySeparatorChar}ShikshaMitra.Application"));
			});
		}
	}

	private void ConfigureConventionalControllers()
	{
		Configure<AbpAspNetCoreMvcOptions>(options =>
		{
			var campusService = typeof(AdmissionCampusAppService);
			var admissionsNamespace = campusService.Namespace!;
			options.ConventionalControllers.Create(typeof(ShikshaMitraApplicationModule).Assembly, settings =>
			{
				// Admissions uses explicit controllers. The current UI also calls the protected campus service.
				settings.TypePredicate = type => type == campusService ||
					(type.Namespace != admissionsNamespace &&
					 type.Namespace?.StartsWith(admissionsNamespace + ".", StringComparison.Ordinal) != true);
			});
		});
	}

	private static string GetSwaggerModule(string ns)
	{
		if (ns.Contains(".HR.") || ns.Contains(".Controllers.HR")) return "v1-hr";
		if (ns.Contains(".Controllers.Academic") || ns.Contains(".Academic.")) return "v1-academic";
		if (ns.Contains(".Controllers.Students") || ns.Contains(".Students.") || ns.StartsWith("ShikshaMitra.Students.")) return "v1-students";
		if (ns.Contains(".Controllers.Finance") || ns.Contains(".Finance.")) return "v1-finance";
		if (ns.Contains(".Controllers.Library") || ns.Contains(".Library.")) return "v1-library";
		return "v1-admin";
	}

	private static string[] GetSwaggerTags(string ns, string controllerName)
	{
		// HR Module — handles both ShikshaMitra.Controllers.HR.* and ShikshaMitra.HttpApi.Controllers.HR.*
		if (ns.Contains(".Controllers.HR."))
		{
			var sub = ns.Split(".Controllers.HR.").Last().Split('.').First();
			return
			[
				sub switch
				{
					"Employees" => "HR - Employees",
					"AttendanceAndLeaves" => "HR - Attendance & Leaves",
					"Payroll" => "HR - Payroll",
					"Calendar" => "HR - Calendar",
					"Reports" => "HR - Reports",
					_ => $"HR - {sub}"
				}
			];
		}

		// Academic Module
		if (ns.Contains(".Controllers.Academic."))
		{
			var sub = ns.Split(".Controllers.Academic.").Last().Split('.').First();
			return
			[
				sub switch
				{
					"HomeworkAssignment" => "Academic - Homework & Assignments",
					"Syllabus" => "Academic - Syllabus",
					"ClassManagement" => "Academic - Class Management",
					"ClassTeacher" => "Academic - Class Teacher",
					"Curriculum" => "Academic - Curriculum",
					"Examination" => "Academic - Examination",
					_ => $"Academic - {sub}"
				}
			];
		}

		// Students Module — handles .Controllers.Students.* and ShikshaMitra.Students.Attendance.*
		if (ns.Contains(".Controllers.Students."))
		{
			var sub = ns.Split(".Controllers.Students.").Last().Split('.').First();
			return
			[
				sub switch
				{
					"Attendances" => "Students - Attendance",
					"Records" => "Students - Records",
					_ => $"Students - {sub}"
				}
			];
		}
		if (ns.StartsWith("ShikshaMitra.Students.Attendance"))
			return ["Students - Attendance"];

		// Finance Module — handles .Controllers.Finance.Setting and .Controllers.Finance (root-level)
		if (ns.Contains(".Controllers.Finance"))
		{
			if (ns.Contains(".Controllers.Finance."))
			{
				var sub = ns.Split(".Controllers.Finance.").Last().Split('.').First();
				return
				[
					sub switch
					{
						"Setting" => "Finance - Settings",
						"StudentFeeAssignment" => "Finance - Student Fee Assignment",
						_ => $"Finance - {sub}"
					}
				];
			}
			return ["Finance - General"];
		}

		// Library Module — handles .Controllers.Library.Setting and .Controllers.Library (root-level)
		if (ns.Contains(".Controllers.Library"))
		{
			if (ns.Contains(".Controllers.Library."))
			{
				var sub = ns.Split(".Controllers.Library.").Last().Split('.').First();
				return
				[
					sub switch
					{
						"Setting" => "Library - Settings",
						"Members" => "Library - Members",
						_ => $"Library - {sub}"
					}
				];
			}
			return ["Library - General"];
		}

		// Admin / everything else
		if (ns.Contains(".Controllers.TenantSettings")) return ["Admin - Tenant Settings"];
		if (ns.Contains(".Controllers.Security")) return ["Admin - Security"];
		if (ns.Contains(".Controllers.Communication")) return ["Admin - Communication"];
		if (ns.Contains(".Controllers.Groups")) return ["Admin - Groups"];

		return [controllerName];
	}

	private static void ConfigureSwaggerServices(ServiceConfigurationContext context, IConfiguration configuration)
	{
		context.Services.AddAbpSwaggerGenWithOAuth(
			configuration["AuthServer:Authority"]!,
			new Dictionary<string, string> { { "ShikshaMitra", "ShikshaMitra API" } },
			options =>
			{
				// Define separate Swagger documents per module
				options.SwaggerDoc("v1-hr", new OpenApiInfo { Title = "HR Module APIs", Version = "v1" });
				options.SwaggerDoc("v1-academic", new OpenApiInfo { Title = "Academic Module APIs", Version = "v1" });
				options.SwaggerDoc("v1-students", new OpenApiInfo { Title = "Students Module APIs", Version = "v1" });
				options.SwaggerDoc("v1-finance", new OpenApiInfo { Title = "Finance Module APIs", Version = "v1" });
				options.SwaggerDoc("v1-library", new OpenApiInfo { Title = "Library Module APIs", Version = "v1" });
				options.SwaggerDoc("v1-admin", new OpenApiInfo { Title = "Admin & Settings APIs", Version = "v1" });

				// Route each API to the correct document based on controller namespace
				options.DocInclusionPredicate((docName, apiDescription) =>
				{
					if (apiDescription.ActionDescriptor is not ControllerActionDescriptor controllerAction)
						return docName == "v1-admin";

					var ns = controllerAction.ControllerTypeInfo.Namespace ?? string.Empty;
					return GetSwaggerModule(ns) == docName;
				});

				options.CustomSchemaIds(type => type.FullName);

				// Sub-group within each document using tags
				options.TagActionsBy(api =>
				{
					if (api.ActionDescriptor is not ControllerActionDescriptor controllerAction)
						return ["Default"];

					var ns = controllerAction.ControllerTypeInfo.Namespace ?? string.Empty;
					return GetSwaggerTags(ns, controllerAction.ControllerName);
				});
			});
	}

	private void ConfigureCors(
		ServiceConfigurationContext context,
		IConfiguration configuration,
		IWebHostEnvironment hostingEnvironment)
	{
		context.Services.AddCors(options =>
		{
			options.AddDefaultPolicy(builder =>
			{
				builder
					.WithOrigins(configuration["App:CorsOrigins"]?
						.Split(",", StringSplitOptions.RemoveEmptyEntries)
						.Select(o => o.RemovePostFix("/"))
						.ToArray() ?? Array.Empty<string>())
					.WithAbpExposedHeaders()
					.WithExposedHeaders("Content-Disposition", "ETag")
					.SetIsOriginAllowedToAllowWildcardSubdomains()
					.AllowAnyHeader()
					.AllowAnyMethod()
					.SetPreflightMaxAge(TimeSpan.FromMinutes(1))
					.AllowCredentials();
			});
		});

		var allowInsecureLocalAuth =
			hostingEnvironment.IsDevelopment() &&
			configuration.GetValue<bool>("AuthServer:DisableTransportSecurityRequirement");

		context.Services.ConfigureApplicationCookie(options =>
		{
			ApiCookieAuthentication.Configure(options);
			ApiCookieAuthentication.ConfigureSessionLifetime(options,
				TimeSpan.FromHours(Math.Clamp(configuration.GetValue("Security:SessionMaxHours", 12), 1, 24)));
			options.Cookie.SecurePolicy = allowInsecureLocalAuth
				? CookieSecurePolicy.SameAsRequest
				: CookieSecurePolicy.Always;
			options.Cookie.SameSite = allowInsecureLocalAuth
				? SameSiteMode.Lax
				: SameSiteMode.None;
		});
		context.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
	}
	private X509Certificate2 GetEncryptionCertificate(IWebHostEnvironment environment, IConfiguration config)
	{
		return OpenIddictCertificateStore.GetOrCreate(
			Path.Combine(environment.ContentRootPath, "encryption-certificate.pfx"),
			config["MyAppCertificate:X590:Password"],
			"CN=ShikshaMitra Encryption",
			X509KeyUsageFlags.KeyEncipherment);
	}

	private X509Certificate2 GetSigningCertificate(IWebHostEnvironment environment, IConfiguration config)
	{
		return OpenIddictCertificateStore.GetOrCreate(
			Path.Combine(environment.ContentRootPath, "signing-certificate.pfx"),
			config["MyAppCertificate:X590:Password"],
			"CN=ShikshaMitra Signing",
			X509KeyUsageFlags.DigitalSignature);
	}

	public override Task OnPreApplicationInitializationAsync(ApplicationInitializationContext context)
	{
		var services = context.ServiceProvider;
		return services.GetRequiredService<HrReadActivationWarmup>()
			.StartAsync(services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
	}

	public override void OnApplicationInitialization(ApplicationInitializationContext context)
	{
		var app = context.GetApplicationBuilder();
		var env = context.GetEnvironment();
		var configuration = context.ServiceProvider.GetRequiredService<IConfiguration>();

		QuestPDF.Settings.License = LicenseType.Community;

		if (env.IsDevelopment())
		{
			app.UseDeveloperExceptionPage();
		}

		app.UseMiddleware<ApiPrivacyMiddleware>();
		app.UseAbpRequestLocalization();

		if (!env.IsDevelopment())
		{
			app.UseErrorPage();
		}

		var mvcTiming = context.ServiceProvider.GetService<ApiMvcTiming>();
		mvcTiming?.UseTiming(app);
		// Enforce RFC 7807 ProblemDetails for all /api endpoints.
		app.UseMiddleware<ApiRequestTimingMiddleware>();
		app.UseApiProblemDetails();

		app.UseCorrelationId();
		app.UseStaticFiles();
		context.ServiceProvider.GetRequiredService<HttpPipelinePreparation>().UseRouting(app);
		app.UseRateLimiter();
		app.UseCors();
		app.Use(next => httpContext =>
		{
			Diagnostics.ApiRequestTimingScope.Current?.RecordPayrollCheckpoint(
				HR.Payroll.RunPayroll.PayrollReadCheckpoint.RoutingCompleted);
			return next(httpContext);
		});

		if (env.IsDevelopment() && configuration.GetValue<bool>("DevAutoAuth:Enabled"))
		{
			// app.UseDevAutoAuth();
		}

		var timeRequestPhases = ApiRequestTimingCheckpoints.IsEnabled(configuration, env);
		if (timeRequestPhases) ApiRequestTimingCheckpoints.BeforeAuth(app);
		app.UseAuthentication();
		app.UseAbpOpenIddictValidation();
		app.UseMiddleware<ShikshaMitra.Middleware.AttendanceDeviceAdmission>();

		if (MultiTenancyConsts.IsEnabled)
		{
			app.UseMultiTenancy();
		}

		// Check the resolved tenant account before reserving the endpoint unit of work.
		app.UseMiddleware<ShikshaMitra.Middleware.EmployeeSessionMiddleware>();
		app.UseUnitOfWork();
		app.UseDynamicClaims();
		app.UseMiddleware<ShikshaMitra.Middleware.StudentPortalSessionMiddleware>();
		app.Use(next => httpContext =>
		{
			Diagnostics.ApiRequestTimingScope.Current?.RecordPayrollCheckpoint(
				HR.Payroll.RunPayroll.PayrollReadCheckpoint.AuthenticationCompleted);
			return next(httpContext);
		});
		app.UseAuthorization();
		if (timeRequestPhases) ApiRequestTimingCheckpoints.AfterAuth(app);
		app.Use(next => httpContext =>
		{
			Diagnostics.ApiRequestTimingScope.Current?.RecordPayrollCheckpoint(
				HR.Payroll.RunPayroll.PayrollReadCheckpoint.AuthorizationCompleted);
			return next(httpContext);
		});
		// Swashbuckle resolves the document generator before checking the request path.
		// Keep the UI (including its redirects) and the rest of the pipeline unchanged.
		app.UseWhen(http => http.Request.Path.StartsWithSegments("/swagger"), docs => docs.UseSwagger());
		app.UseAbpSwaggerUI(c =>
		{
			c.SwaggerEndpoint("/swagger/v1-hr/swagger.json", "HR Module APIs");
			c.SwaggerEndpoint("/swagger/v1-academic/swagger.json", "Academic Module APIs");
			c.SwaggerEndpoint("/swagger/v1-students/swagger.json", "Students Module APIs");
			c.SwaggerEndpoint("/swagger/v1-finance/swagger.json", "Finance Module APIs");
			c.SwaggerEndpoint("/swagger/v1-library/swagger.json", "Library Module APIs");
			c.SwaggerEndpoint("/swagger/v1-admin/swagger.json", "Admin & Settings APIs");

			var configuration = context.ServiceProvider.GetRequiredService<IConfiguration>();
			c.OAuthClientId(configuration["AuthServer:SwaggerClientId"]);
			c.OAuthScopes("ShikshaMitra");
		});

		app.Use(next => httpContext =>
		{
			Diagnostics.ApiRequestTimingScope.Current?.RecordPayrollCheckpoint(
				HR.Payroll.RunPayroll.PayrollReadCheckpoint.SwaggerMiddlewareCompleted);
			return next(httpContext);
		});
		app.UseAuditing();
		app.UseAbpSerilogEnrichers();
		if (timeRequestPhases) ApiRequestTimingCheckpoints.BeforeEndpoint(app);
		app.Use(next => httpContext =>
		{
			Diagnostics.ApiRequestTimingScope.Current?.RecordPayrollCheckpoint(
				HR.Payroll.RunPayroll.PayrollReadCheckpoint.EndpointDispatchStarted);
			return next(httpContext);
		});
		mvcTiming?.BeforeEndpoint(app);
		app.UseEndpoints(endpoints =>
		{
			endpoints.MapHealthChecks("/health/payroll-snapshot", new HealthCheckOptions
			{
				Predicate = registration => registration.Name == "payroll_snapshot_schema"
			});
		});
		app.UseConfiguredEndpoints();
	}

	public override async Task OnApplicationInitializationAsync(ApplicationInitializationContext context)
	{
		var access = Environment.ProcessorCount > 1
			? AccessServiceWarmup.StartAsync(context.ServiceProvider)
			: Task.CompletedTask;
		try
		{
			OnApplicationInitialization(context);
		}
		finally
		{
			await access;
		}

        if (!context.ServiceProvider.GetRequiredService<IConfiguration>().GetValue<bool>("BackgroundWorkers:IsEnabled", true)) return;
		await SmtpPasswordStartupInitializer.ConfigureAsync(context.ServiceProvider);
		await context.AddBackgroundWorkerAsync<AssignmentScheduledPublicationWorker>();
		await context.AddBackgroundWorkerAsync<HomeworkScheduledPublicationWorker>();
		await context.AddBackgroundWorkerAsync<AcademicNotificationDispatchWorker>();
		await context.AddBackgroundWorkerAsync<DirectMobilePushDispatchWorker>();
		await context.AddBackgroundWorkerAsync<AcademicNotificationReminderWorker>();
		await context.AddBackgroundWorkerAsync<AcademicNotificationHealthWorker>();
		await context.AddBackgroundWorkerAsync<AdmissionCycleScheduleWorker>();
		await context.AddBackgroundWorkerAsync<StudentRecordScheduleWorker>();
		await context.AddBackgroundWorkerAsync<StudentRecordReportWorker>();
		await context.AddBackgroundWorkerAsync<StudentRecordReportRetentionWorker>();
		await context.AddBackgroundWorkerAsync<StudentRecordTransitionWorker>();
		await context.AddBackgroundWorkerAsync<StudentCredentialEmailWorker>();
		await context.AddBackgroundWorkerAsync<AttendanceMailWorker>();
		await context.AddBackgroundWorkerAsync<AdmissionInquiryQualificationEmailWorker>();
		await context.AddBackgroundWorkerAsync<ExamAutoCompleteWorker>();
		await context.AddBackgroundWorkerAsync<HrDashboardPreviewRefreshWorker>();
		await context.AddBackgroundWorkerAsync<StudentDashboardPreviewRefreshWorker>();
		await context.AddBackgroundWorkerAsync<HrReportingRetentionWorker>();
		await context.AddBackgroundWorkerAsync<InstituteReportRetentionWorker>();
		await context.AddBackgroundWorkerAsync<LibraryNotificationReminderWorker>();
		await context.AddBackgroundWorkerAsync<LeaveYearEndSettlementPreviewWorker>();
		await context.AddBackgroundWorkerAsync<ConcessionDocumentUploadCleanupWorker>();
		await context.AddBackgroundWorkerAsync<SchoolIdentityDraftCleanupWorker>();
	}
}

internal sealed class ApplicationModelSource(ModelSourceDependencies dependencies) : ModelSource(dependencies);
