# API performance diagnostics

The API host measures requests under `/api` without logging bodies, query strings,
authorization headers, SQL text or SQL parameters. Authentication, tenant and scope
checks still run normally. No database migration or additional service is required.

## Response timing

`Server-Timing` reports milliseconds measured when response headers start:

| Metric | Meaning |
|---|---|
| `app` | Time since the request entered the API timing middleware |
| `db` | Sum of EF command execution durations, including failed commands |
| `db-open` | Sum of completed EF connection-open durations, including provider/pool waiting inside Open |

The database metric measures command execution through EF events. It does not
include all reader consumption, EF model building, query compilation or non-EF
database calls. Concurrent durations can overlap; do not subtract their sum from
request duration to calculate an exact non-database duration.

With `PerformanceDiagnostics__IncludeRequestPhases=true` (on in Staging only),
the same header also shows completed pipeline phases:

| Metric | Meaning |
|---|---|
| `pre-auth` | Timing middleware to authentication, including routing, rate limiting and CORS |
| `auth` | Authentication through authorization, including tenant resolution, unit-of-work setup and dynamic claims |
| `post-auth` | Authorization to the endpoint boundary, including the general request middleware |
| `endpoint` | Endpoint dispatch, MVC filters, application work and start of the response |

A short circuit omits phases without both timestamps. The durations end at
response start, not the end of body transfer. Do not add `db` to the request phases:
it measures work that overlaps them. Azure queueing before middleware is not included.

Run Payroll register and current-preview reads also report `payroll-*` intervals between completed steps.
These cover routing, authentication and claim resolution, authorization, MVC entry, service entry, academic year, staff scope, and saved preview selection.
The authorization intervals distinguish policy resolution, the identity and denial check, and the existing permission providers.
After authorization, the intervals distinguish Swagger middleware, auditing and logging middleware, MVC invoker setup, controller activation, model binding, and the action filters before the body runs.
Full register reads identify count, page selection, details, and status separately.
Opening rows omit the full-register phases they skip.
Action exit and response-header timings show the remaining time after the last recorded read.

## Measure MVC phases on a local host

Run the same Release build twice against an isolated synthetic school with real authorization.
For the second process only, set `PerformanceDiagnostics__MeasureMvcPhases=true` in its Development environment.
Leave this option unset on shared hosts.
The [probe](../../../src/ShikshaMitra.HttpApi.Host/Diagnostics/ApiMvcTiming.cs) ignores it outside Development and registers no listener, controller decorator or middleware when disabled.
It samples the first 500 requests under `/api` per process and writes an informational `ApiMvcTiming` record at response completion.
No extra response headers or client switches are added.

Compare the first authorized request and repeated requests separately.
For example, open Library Dashboard and then All Books, confirm the expected rows and compare the first and second `BookController.GetListAsync` records.
Use the same school, year, account and page in each run.
Keep the first visit after sign-in separate from a visit with an existing session.
Use client timings through the complete body for latency comparisons.
Use the instrumented run for attribution because observing MVC events adds work.

| Interval | Boundaries |
|---|---|
| `ToEndpointMs` | API timing entry to endpoint dispatch, including authentication and authorization |
| `ToMvcMs` | Dispatch to MVC's before-action event, including invoker setup |
| `BeforeFactoryMs` | MVC entry to the controller factory call, including applicable authorization and resource filters |
| `ActivationMs` | The original controller factory call, including dependency resolution and property activation |
| `BindingMs` | Factory return to first action filter or method, including model binding, validation and MVC setup between these boundaries |
| `ActionFiltersMs` | First action filter to method entry, including argument preparation |
| `MethodMs` | Typed before and after controller method events, including awaited work and result conversion |
| `ToResultMs` | Method exit to result execution, including action filter unwind and result filter entry |
| `ResultMs` | Result execution, including formatting, serialization and writes performed there |
| `MvcExitMs` | Result exit to MVC exit, including remaining filter and cleanup work |
| `TailMs` | MVC exit to the server completion callback, including outer middleware and any earlier completion callbacks |

Missing boundaries produce null intervals, including when a denial or validation error skips the method.
The filter and result intervals include framework work and waits.
They cannot isolate filter CPU or JSON serialization alone.
`ResponseStartMs` and `CompletionMs` are cumulative offsets from timing entry to `OnStarting` and `OnCompleted`.
Response start can fall inside any phase or follow MVC exit.
Completion describes a server callback and cannot prove client receipt.
Check status and cancellation separately.
Never add the offsets, EF counters, existing payroll checkpoints or `Server-Timing` metrics to the interval sum.
The payroll controller checkpoint runs inside its constructor and can include earlier MVC work.
Run `ApiMvcTiming_Tests` and `ApiRequestTiming_Tests` after framework upgrades.

## Cold startup

### Comparing a startup-optimized publish

The API host supports an explicit Release option for testing a platform-specific ReadyToRun publish with dynamic profile-guided optimization disabled.
Tiered compilation remains enabled.
Use a clean checkout and separate output directories for the control and candidate.
The example targets Linux x64 and requires the matching runtime.

```sh
dotnet publish src/ShikshaMitra.HttpApi.Host -c Release -o ../control
dotnet publish src/ShikshaMitra.HttpApi.Host -c Release -r linux-x64 --no-self-contained -p:StartupOptimizedPublish=true -o ../candidate
```

Verify the runtime identifier in the published dependency manifest, the native image in the host assembly and `System.Runtime.TieredPGO` in the runtime configuration before comparing builds.
Use a supported [SDK and target combination](https://learn.microsoft.com/en-us/dotnet/core/deploying/ready-to-run#cross-platformarchitecture-restrictions) and confirm the worker architecture before deploying.
The ordinary publish and the migration runner keep their existing settings.
The [staging workflow](../../../.github/workflows/deploy.yml) builds a framework-dependent `win-x86` package on Windows for the 32-bit IIS worker.
Keep the DLL entry point and use standard per-assembly ReadyToRun.
Recheck the target and IIS configuration if the App Service platform changes.
To roll back this build profile, restore the ordinary Release publish step and remove the profile-specific verification step together.
Measure process launch to readiness separately from a fresh browser navigation immediately after readiness.
Use another clean process for password sign-in and time the first page after login separately.
Verify actual authorized data, usable controls, repeat requests and sustained concurrent response times against the ordinary publish.
Avoid authenticated requests before the measured navigation and keep school and permission checks live throughout.
Repeat on each target platform before adopting this option because startup and steady-state costs can differ.

Verify tenant seeding with native code enabled as well as requests against an existing seeded database.
If a ReadyToRun-only dispatch error occurs, reproduce the smallest affected call and compare it with `DOTNET_ReadyToRun=0` in an isolated process.
The tenant seeder step keeps the asynchronous dispatch delegate non-generic while resolving the original concrete seeder type from the same service scope.
This avoids the generic async delegate failure observed in the local native assembly experiment. Keep tenant selection, seed ordering, completion markers, and permission grants covered by the existing seeder regressions.

### Application startup and metadata

During host construction, ABP generates class proxies for concrete registrations separately from interface interception.
The [host selector](../../../src/ShikshaMitra.HttpApi.Host/Extensions/ApplicationServiceProxies.cs) skips class generation only for direct application service subclasses in this application with no overridable methods of their own and no use of the inherited policy or localization hooks.
Interface registrations keep their interceptors.
Keep the class proxy when adding calls to `CheckPolicyAsync`, `CreateLocalizer` or `L`.
Run `ApplicationServiceProxy_Tests` after changing service inheritance, these hooks or ABP versions.
The tests check the compiled application assembly and resolve services through the API host.

When profiling registration, time `builder.Build()` separately from module configuration and application initialization.
On multicore hosts ABP prepares [default EF repositories](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/DefaultRepositoryRegistration.cs) on a private service collection during module configuration.
Preparation uses a dedicated worker because module configuration synchronously consumes its result.
The main thread applies custom repositories first, then adds missing default aliases with their original read-only tracking callbacks.
Single-processor hosts use ABP's ordinary registration path.
After ABP upgrades run `RepositoryRegistration_Tests` to compare descriptor order, overrides, lifetimes and callbacks and check both tracking modes on the real host.

During this build the [interceptor cache](../../../src/ShikshaMitra.HttpApi.Host/Extensions/ServiceInterceptorCache.cs) shares ABP's type checks when one implementation backs multiple service registrations.
Only the built-in authorization, auditing, unit of work, feature and change tracking registrars share results.
Keyed registrations and custom callbacks keep their original behavior.
The host restores the callbacks after the build and retains no cache of permissions or service instances.
After ABP upgrades run `HostStartup_Tests` to compare interceptor order with the original callbacks on every repeated implementation.
If any registrar starts depending on more than the implementation type, remove it from the cache.
On multicore hosts [class proxy preparation](../../../src/ShikshaMitra.HttpApi.Host/Extensions/ApplicationServiceProxies.cs) runs alongside module registration.
Startup-critical service discovery, class proxy and constructor preparation run on dedicated workers. The service registrar synchronously waits for each assembly's scan, which can stall if it queues a scan to the same ThreadPool currently running startup.
Autofac generates the proxy type for concrete application services that still need class interception.
The same worker prepares the class proxies for ABP's `IdentityUserManager` and `OrganizationUnitManager` because their large virtual APIs otherwise delay container construction.
The temporary descriptors never enter the container or resolve a service.
ABP selects the actual interceptors and lifetimes when building the host.
After Autofac or Castle changes, use `ApplicationServiceProxy_Tests` to check cached type reuse across scopes and independent service instances.
On multicore hosts [constructor warmup](../../../src/ShikshaMitra.HttpApi.Host/Diagnostics/ServiceConstructorWarmup.cs) prepares Autofac constructor invokers on one worker while the host builds its container.
It reads a snapshot of closed implementation types and never creates a service or calls a factory.
The host waits for that worker before initialization and uses the ordinary build path on a single processor.
Run `ServiceConstructorWarmup_Tests` and repeat the paired startup measurements after changing Autofac because reuse of compiled invokers depends on its constructor cache.
Count generated proxy types in a separate diagnostic run so inspecting the dynamic assembly does not distort first use.
MVC controller discovery also uses bounded dedicated workers (up to four) so action descriptor creation can finish when background EF and proxy warmup occupy the shared ThreadPool. Completed controller models are merged in the original order.

Run the [startup worker contention probe](../../../test/ShikshaMitra.StartupPreparation.Probe/Program.cs) against the already-built host to exercise these waits without modifying the test runner's ThreadPool or connecting to a database. Set the worker limit in a separate shell:

```powershell
dotnet build test/ShikshaMitra.StartupPreparation.Probe
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:DOTNET_ThreadPool_ForceMinWorkerThreads = '1'
$env:DOTNET_ThreadPool_ForceMaxWorkerThreads = '1'
dotnet test/ShikshaMitra.StartupPreparation.Probe/bin/Debug/net10.0/ShikshaMitra.StartupPreparation.Probe.dll src/ShikshaMitra.HttpApi.Host/bin/Debug/net10.0
Remove-Item Env:DOTNET_PROCESSOR_COUNT, Env:DOTNET_ThreadPool_ForceMinWorkerThreads, Env:DOTNET_ThreadPool_ForceMaxWorkerThreads
```

During ABP pre-initialization the API starts one [warmup service](../../../src/ShikshaMitra.HttpApi.Host/Diagnostics/HrReadActivationWarmup.cs) using the final container.
The host monitors that same instance without repeating the work.
EF can serialize model creation across contexts.
Prepare the settings model first so startup settings reads can proceed while the main model builds.
Next prepare the [school access model](../../../src/ShikshaMitra.EntityFrameworkCore/HostTenants/AccessReadDbContext.cs) so the tenant and account checks can run while the main model builds.
On the same worker, prepare the authentication and directory models and their table mappings in separate scopes.
Prepare the OpenIddict, audit logging, permission and feature models and their table mappings on this same worker.
On multi-core hosts, the regular application context uses its own EF model source and starts building concurrently on a dedicated worker.
Subsequent requests reuse the model while resolving live tenant, permission and scope filters per request.
Single-processor hosts prepare the regular model after the small models.
This lets the server validate the client, evaluate the module mask and persist the grant audit record while EF builds the full model.
Only prepare metadata for the permission and feature stores.
The request still reads current grants and evaluates all providers.
An audit wait after the grant response can delay a subsequent GET on the same connection.
Do not request a token or resolve a school during preparation.
Use `ApiRequestTiming_Tests` and `StartupModelSource_Tests` to check model order, provider isolation, scope disposal and single execution.
Compare the end of directory preparation with readiness and the first parsed staff page.
Check a fresh password grant and its following GET separately from the first page opened with a saved sign-in.
Measure entry to the controller and completion of the first response separately.
A request can still wait for the main model inside the endpoint.
For the [salary editor](../../modules/hr/architecture.md), compare compensation history and activation readiness together on the first signed-in visit after a process restart.
Record browser GETs, physical connection opening, controller time and process launch to `Application started` separately.
The editor reads use their own model and compile plans after the host starts without requiring the regular model to be ready.
When the regular EF model is still building after the host starts listening, simultaneous header reads may block workers on the EF model lock.
During that interval a multi-core host with the default worker minimum below ten allows ten workers to start without waiting for the thread pool to grow.
The host restores the previous minimum when the model finishes or fails and leaves the worker maximum, I/O settings and database pool unchanged.
Run `PayrollReadPlan_Tests` and `EmployeeIdentityBoundaryApi_Tests` to check model isolation, plan reuse and live employee filters.
Check an inactive school and a disabled login separately and repeat after reactivation to cover both rejection paths.
Run `AccessReadModel_Tests`, `HostTenantApi_Tests` and `NotificationSelfApi_Tests` for model, routing and account changes.
The main EF warmup includes the relational model so that a request after warmup can compile without building table mappings.
A request arriving earlier may still wait for those mappings.
Keep entity sets on [the main context](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/ShikshaMitraDbContext.cs) and its partials as getter-only properties backed by `Set<TEntity>()`.
Adding a setter makes EF initialize that set on every context, including requests that never use it.
Run `StartupModel_Tests` and `ApiRequestTiming_Tests` after changing set declarations or model preparation.
The main context batches assembly mappings so EF runs delayed conventions before the remaining provider-specific configuration and query filters.
Check complex properties, owned JSON and global filters after adding a mapping that depends on discovery order.
The main context skips unused property attribute conventions for backing fields, length, precision, Unicode, column names and comments.
Use fluent mappings for those facets or restore the corresponding convention before introducing an attribute on a mapped type.
After an EF or ABP upgrade, check inherited members and compare runtime and design metadata, filters, converters and schema SQL for PostgreSQL and SQLite.
Run the [strict snapshot check](../../modules/hr/testing.md#local-payslip-browser-verification) in a separate process from runtime projection tests.
The [design factory](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/ShikshaMitraDbContextFactory.cs) and [runtime module](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/ShikshaMitraEntityFrameworkCoreModule.cs) select different process-wide Npgsql timestamp modes.

In parallel with model preparation, use one service activation sequence.
On multicore hosts start with the session and permission providers.
Prepare the concrete academic year and user scope services used by conventional MVC routes, then the interfaces used by Library Dashboard, Books and Members.
Only construct the services in disposable scopes.
Every request must still resolve its own tenant, grants, visible years and records.
On multi-core hosts prepare the salary editor, statutory and manual attendance dependencies before the attendance register and staff search.
Then prepare the shared header services for school branding, appraisal deadlines and the inbox in separate disposable scopes, followed on multi-core hosts by school details and preferences.
These three reads arrived together on HR entry and spent several seconds before their action methods started.
Only after the header and model preparation finish, resolve Run Payroll, the report workspace and table export in order.
Check both the first register visit and the first payroll or report visit when changing this order.
Check the one-time startup CPU cost separately from steady-state worker CPU.
No header method runs and no per-user data is cached during preparation.
The directory endpoints resolve only the service for the current action.
Run `EmployeeDirectoryActivation_Tests` and the employee HTTP tests after changing that boundary.
Each step has its own short-lived scope and logs elapsed time.

[Employee session middleware](../../../src/ShikshaMitra.HttpApi.Host/Middleware/EmployeeSessionMiddleware.cs) checks the current school account on each protected API call.
[AuthenticationDbContext](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/AuthenticationDbContext.cs) serves ABP identity stores, current permission denials and portal login eligibility.
The [request write guard](../../../src/ShikshaMitra.HttpApi.Host/Middleware/RequestWriteGuard.cs) limits password grants to sign-in state, including failed attempts and security logs.
It rejects identity and business changes during staff list and picker requests.
[EmployeeDirectoryDbContext](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/EmployeeDirectoryDbContext.cs) serves staff, assignment, visibility and shift snapshot queries and rejects tracked changes in every scope.
The [school session query](../../../src/ShikshaMitra.EntityFrameworkCore/TenantSettings/InitialSetup/EfCoreInitialSetupQuery.cs) uses that same read-only model to read the saved completion flag through the school index without loading the draft.
Only schools without saved progress need a second statement to check explicit legacy state and then a valid academic structure.
That statement rechecks progress so a workflow saved between the two reads still takes precedence.
Check that permission snapshots still reflect deactivation, role removal and explicit denial on the next request.
Both contexts use the current connection and ABP unit of work.
Keep migrations and business writes on `ShikshaMitraDbContext`.
Generic `IdentityUser` and `IdentityRole` repositories use that context and load the same details as ABP's identity repositories.
`GetAsync` and `FindAsync` include details by default, so pass `includeDetails: false` when only account or role fields are needed.
Each context type has a fixed model independent of the endpoint, grant type and request order.
Measure both orders on separate launches and report the password grant and the following page separately.
In a separate diagnostic run, compare EF context initialization and the first account and directory commands against the end of main model preparation.
Group commands by context type and confirm neither operation waits for the full application model.
Compare runtime contention events on the request thread with model initialization and the first account query.
Keep the PostgreSQL row lock protecting [concurrent sign-ins](../../modules/host-tenants/testing.md#concurrent-sign-ins).
Run `EmployeeDirectoryModel_Tests` after mapping or provider changes and repeat the [live access checks](../../modules/hr/testing.md#focused-test-map).
Warmup does not query a school or run a business operation.
Failures log only the step, elapsed time and exception type.
Normal requests still resolve their own dependencies and enforce authorization.
The host can serve requests before warmup completes, so an immediate first request can still wait for model construction.

Admission preparation follows table export on the same activation sequence.
This keeps the Inquiry list, Pipeline and application start dependencies from competing with payroll and reporting for first-use proxy generation.
Check the first school session, academic years, scope hierarchy and subsequent Library overview together, including a run before model preparation finishes.
Report time from host launch and from first request separately.
The host does not wait for these optional service activations before accepting requests.
Preparation is limited to metadata and service construction in short-lived scopes.
`HrReadActivationWarmup.AdmissionMetadataReady` identifies when this metadata preparation has finished for diagnostic tests.
The host begins accepting requests when its existing startup sequence completes.
Measure an immediate first admission response on a fresh process and a separate first response after metadata preparation, including process-to-readiness time for both.
Keep the same PostgreSQL pooling and timestamp configuration across the comparison.

Measure process entry to host start, first response headers and full body completion separately.
Compare total time from process entry to a completed first request and repeat with an equal idle interval on both builds.
Report that interval separately.
Record context construction, model discovery and configuration, finalization and relational mapping separately.
Measure their overlap with module initialization and the time until the host starts.
For the first query on the main context, time `QueryCompilationStarting` through `QueryExecutionPlanned` separately from database execution.
Avoid logging query expressions, values or tenant details.
Compare allocations and working set through the first completed request because overlapping work can increase memory at host start.
For a deeper runtime investigation, record `System.Runtime.JitInfo.GetCompilationTime(false)` and `GetCompiledMethodCount(false)` deltas at host readiness and at the first response.
These are process-wide counters and can include concurrent startup workers. Compare them with MVC and EF timing and record available system memory and concurrent build activity.
Keep cold measurements from resource-contended runs separate from controlled comparisons.
Run a fresh process for each first route and compare subsequent requests in the same process.
The `db` timing omits model discovery, and a successful health check does not establish that the first school request is warm.

## Slow-request log

Requests taking at least 2,000 ms produce one `SlowApiRequest` warning with:
`TraceId`, method, parameterized route, status, elapsed time, command count,
total command time, maximum command time and connection-open time.
When available, the warning includes the same Run Payroll phase timings as the response.

The [request observer](../../../src/ShikshaMitra.HttpApi.Host/Diagnostics/ApiRequestTimingObserver.cs) counts successful EF opens separately from Npgsql connection creation and queue events.
These fields appear only in the warning.

| Field | Meaning |
|---|---|
| `DbOpenCount`, `DbConnectionOpenMs` | Completed EF opens and their total elapsed milliseconds, including checkouts of existing pooled connections |
| `PgPhysicalOpens`, `PgPhysicalOpenMs` | New physical connections observed on this request and total creation time reported by Npgsql |
| `PgPoolWaits`, `PgPoolWaitMs` | Requests for a connection that entered the Npgsql queue and total time until leaving that queue |

The counters include Npgsql events on the request's async flow and ignore instrument tags, including pool names.
Creation and queue intervals can fall inside EF open time, and concurrent waits can overlap.
Keep the totals separate.
A fast pooled checkout can increase `DbOpenCount` with zero physical opens or queue waits.
Check driver instrumentation after upgrades before interpreting missing events as proof of healthy connections.

`PerformanceDiagnostics__SlowRequestMilliseconds` overrides the threshold.
Zero logs every API request for a short diagnostic run; the default avoids that
volume. Invalid or negative values fall back to 2,000 ms. Normal EF SQL logging
and sensitive-data logging stay disabled.

## Investigating high browser TTFB

| Evidence | Next check |
|---|---|
| High `app` and high maximum command time | Database query plan, locks and database resources for that route |
| High command count and cumulative command time | Repeated reads and avoidable sequential round trips |
| High `db-open` and `PgPoolWaitMs` | Check concurrent borrowers, transaction lifetimes and cancellation before changing pool capacity |
| High `db-open` and `PgPhysicalOpenMs` | Compare new connection frequency, connectivity, TLS and database login timings |
| High `db-open` with little observed queue or creation time | Match runtime queue length, CPU, GC pauses and driver events to the same request interval |
| High `app` with low recorded database time | Unmeasured processing/dependencies, reader consumption, cold EF initialization or host contention |
| Low `app` with high browser TTFB | Time before middleware entry, hosting/proxy queues and network path |

These are investigation directions, not automatic diagnoses. Compare the same
request and check cold and warm requests separately before changing hosting,
pool limits, indexes or caching. Headers and warnings become available only
after the updated backend is deployed.

## Connection reuse after a quiet period

Six requests for the shared header and Payroll Overview started within 8 ms in a staging trace.
Two of those calls spent 2.40 and 4.74 seconds respectively creating new physical connections, with no time reported in the driver queue.
The [API host](../../../src/ShikshaMitra.HttpApi.Host/Settings/DefaultDatabasePool.cs) lets its single-host default pool retain six connections as they are used, capped by the existing maximum.
The [Npgsql idle pruning rules](https://www.npgsql.org/doc/connection-string-parameters.html#pooling) still apply above this minimum.
The host does not open six connections at startup.
Budget for retained sessions per application instance.
Lifetime expiry, network failure, server-side idle limits and bursts above the retained count can still trigger new connections.

An explicit `Minimum Pool Size`, including zero, overrides the default.
The policy skips unpooled and multi-host connections and leaves named settings, per-tenant connection strings and the separate migrator unchanged.
Keep TLS settings, maximum pool size and timeouts intact when comparing traces.

Run [DefaultDatabasePool_Tests](../../../test/ShikshaMitra.HttpApi.Tests/Infrastructure/Safety/DefaultDatabasePool_Tests.cs) to check the registered host options.
For a local reuse check, use a fresh disposable PostgreSQL pool with six slots, a two-second idle lifetime and one-second pruning interval.
Hold six connections together, record their `pg_backend_pid()` values, release all six and wait at least five seconds.
Repeat twice and compare the number of reused processes with the minimum explicitly set to zero and with the host policy.
Repeat with two slots to verify the maximum wins.
On staging compare first use and a second pass after the normal idle window, counting physical opens and pool waits separately.

## Validation

`ApiRequestTiming_Tests` uses an actual SQLite command through EF diagnostics and
an HTTP test server to check timing headers, unchanged response behavior, absence
of request/SQL secrets in warnings, non-API bypass, concurrent-request isolation,
and configured phase timings with normal and short-circuited requests.
The meter test also checks that physical opens and queue waits are attributed to one request without logging tags.
When upgrading Npgsql, repeat the check against a disposable local PostgreSQL pool with one slot.
Hold the first connection, queue a second open, release the first, then repeat with cancellation.
Verify that both waits have matching queue entry and exit events and a later checkout reuses the connection.

Source: `src/ShikshaMitra.HttpApi.Host/Diagnostics/` and
`src/ShikshaMitra.HttpApi.Host/Middleware/ApiRequestTimingMiddleware.cs`.
