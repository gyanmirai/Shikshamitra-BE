using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

[RemoteService(false)]
public class PayslipIssuanceService(
	IRepository<PayslipDocument, Guid> documents,
	IRepository<PayslipSettings, Guid> settings,
	IEmployeeRepository employees,
	IEmployeePayrollDetailsRepository payrollDetails,
	SalarySlipSnapshotReader snapshots,
	HrAttendanceTimeZoneStore timeZones,
	IPayrollInputRevisionStore revisions,
	PayslipDeliveryQueue deliveryQueue,
	PayslipPdfService pdfService, PayrollDocumentSchoolService identity) : ApplicationService
{
	private IReadOnlyDictionary<Guid, Employee>? employeeBatch;
	private IReadOnlyDictionary<Guid, EmployeePayrollDetails>? bankBatch;
	private PayslipSettings? cachedSchool;
	private PayrollDocumentSchool? cachedIdentity;
	private byte[]? cachedLogo;
	private bool logoLoaded;
	internal async Task<IDisposable> BeginEmployeeReadBatchAsync(IReadOnlyCollection<Guid> ids)
	{
		var previousEmployees = employeeBatch; var previousBank = bankBatch;
		employeeBatch = (await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync()).Where(x => ids.Contains(x.Id)))).ToDictionary(x => x.Id);
		bankBatch = (await AsyncExecuter.ToListAsync((await payrollDetails.GetQueryableAsync()).Where(x => ids.Contains(x.EmployeeId)))).ToDictionary(x => x.EmployeeId);
		return new Volo.Abp.DisposeAction(() => { employeeBatch = previousEmployees; bankBatch = previousBank; });
	}
	public async Task<PayslipDocument> IssueAsync(SalarySlip slip,
		ShikshaMitra.HR.Payroll.RunPayroll.PayrollRunItemSnapshot snapshotEvidence, bool fromPayrollLock = false)
	{
		var existing = await documents.FindAsync(x => x.SalarySlipId == slip.Id && x.Revision == 1);
		if (existing != null) return existing;
		var employee = employeeBatch?.GetValueOrDefault(slip.EmployeeId) ?? await employees.GetAsync(slip.EmployeeId, includeDetails: false);
		var details = bankBatch == null ? await payrollDetails.GetByEmployeeIdAsync(slip.EmployeeId) : bankBatch.GetValueOrDefault(slip.EmployeeId);
		if (snapshotEvidence.EmployeeId != slip.EmployeeId || snapshotEvidence.MonthYear != slip.MonthYear || snapshotEvidence.TenantId != slip.TenantId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var basis = FrozenPayrollAttendanceBasis.Read(snapshotEvidence.CorrectionBasisVersion, snapshotEvidence.CorrectionBasisJson);
		if (basis is not null) await ValidateIssuanceBasisAsync(snapshotEvidence, basis);
		var earnings = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshotEvidence.EarningComponentsJson);
		var deductions = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshotEvidence.DeductionComponentsJson);
		var contributions = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshotEvidence.EmployerContributionsJson);
		PayrollSnapshotTotalGuard.EnsureMatchesLineItems(snapshotEvidence, earnings, deductions);
		if (!SalarySlipSnapshotMatcher.SalarySlipMatchesSnapshot(slip, snapshotEvidence, earnings, deductions, contributions))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var dto = SalarySlipProjection.ToDto(slip, employee, snapshotEvidence, details);
		var documentId = GuidGenerator.Create();
		dto.DocumentId = documentId;
		dto.DocumentRevision = 1;
		dto.Status = SalarySlipStatus.Finalized;
		dto.ProcessedDate = Clock.Now;
		dto.SlipNumber = $"PS-{slip.Id:N}-R1";
		var school = await EnsureSchoolConfiguredAsync();
		var model = await PrepareModelAsync(dto, school);
		var bytes = pdfService.Generate(model);
		var document = new PayslipDocument(documentId, slip.TenantId, slip.Id, slip.EmployeeId,
			slip.MonthYear, 1, dto.ProcessedDate, CurrentUser.Id, JsonSerializer.Serialize(dto), bytes,
			correctionBasisVersion: basis?.Version,
			correctionBasisJson: basis is null ? null : JsonSerializer.Serialize(basis with { RootSourceDocumentId = documentId }));
		await documents.InsertAsync(document, autoSave: false);
		if (school.AutomaticEmail) await deliveryQueue.QueueAsync(document, document.Id, automatic: true,
			fromPayrollLock ? ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock
			: ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
		return document;
	}

	private async Task ValidateIssuanceBasisAsync(PayrollRunItemSnapshot snapshot, FrozenPayrollAttendanceBasis basis)
	{
		if (basis.EmployeeId != snapshot.EmployeeId || basis.TenantId != snapshot.TenantId || basis.Month != snapshot.MonthYear ||
			basis.BasisDays != snapshot.BasisDays || basis.RootSourceDocumentId.HasValue ||
			snapshot.CorrectionBasisInputRevision != basis.InputRevision)
			throw FrozenPayrollAttendanceBasis.Invalid();
		var reviewedFallbackZones = basis.Days.Where(day => day.UsesCurrentZone).Select(day => day.SchoolTimeZoneId)
			.Distinct(StringComparer.Ordinal).ToList();
		if (basis.Days.Any(day => day.Mode.HasValue && HrAttendanceTimeZoneStore.TryResolve(day.SchoolTimeZoneId) is null))
			throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		if (reviewedFallbackZones.Count > 0)
		{
			var current = await timeZones.ReadAsync();
			if (current.Zone is null) throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
			if (reviewedFallbackZones.Count != 1 || !string.Equals(reviewedFallbackZones[0], current.Key, StringComparison.Ordinal))
				throw FrozenPayrollAttendanceBasis.Invalid();
		}
		if (await revisions.ReadAsync() != basis.InputRevision) throw FrozenPayrollAttendanceBasis.Invalid();
	}

	public async Task<PayslipDocument> GetCurrentAsync(Guid slipId)
	{
		var query = await documents.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.SalarySlipId == slipId)
			.OrderByDescending(x => x.Revision)) ?? throw new BusinessException(HRErrorCodes.PayslipDocumentRequired);
	}

	public async Task<PayslipDocument> IssueCorrectionAsync(SalarySlip slip, PayslipDocument previous,
		Guid requestId, string reason)
	{
		if (slip.Status != SalarySlipStatus.Finalized || (await GetCurrentAsync(slip.Id)).Id != previous.Id)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var employee = employeeBatch?.GetValueOrDefault(slip.EmployeeId) ?? await employees.GetAsync(slip.EmployeeId, includeDetails: false);
		var details = bankBatch == null ? await payrollDetails.GetByEmployeeIdAsync(slip.EmployeeId) : bankBatch.GetValueOrDefault(slip.EmployeeId);
		var snapshot = await snapshots.GetAsync(slip.EmployeeId, slip.MonthYear);
		var dto = SalarySlipProjection.ToDto(slip, employee, snapshot, details);
		var school = await EnsureSchoolConfiguredAsync();
		dto.DocumentId = GuidGenerator.Create();
		dto.DocumentRevision = previous.Revision + 1;
		dto.ProcessedDate = Clock.Now;
		dto.SlipNumber = $"PS-{slip.Id:N}-R{dto.DocumentRevision}";
		var model = await PrepareModelAsync(dto, school);
		var document = new PayslipDocument(dto.DocumentId.Value, slip.TenantId, slip.Id, slip.EmployeeId,
			slip.MonthYear, dto.DocumentRevision.Value, dto.ProcessedDate, CurrentUser.Id,
			JsonSerializer.Serialize(dto), pdfService.Generate(model), previous.Id, reason, requestId,
			previous.CorrectionBasisVersion, previous.CorrectionBasisJson);
		await documents.InsertAsync(document);
		if (school.AutomaticEmail) await deliveryQueue.QueueAsync(document, document.Id, automatic: true);
		return document;
	}

	public async Task<PayslipDocument> ReplaceFactsAsync(SalarySlip slip, PayslipDocument previous, Guid requestId, string reason)
	{
		var historical = await FindHistoricalReplacementAsync(previous, requestId, reason);
		return await ReplaceFactsAsync(slip, previous, requestId, reason, historical, ensureNoPendingCorrectionAsync: null);
	}

	internal async Task<PayslipDocument?> FindHistoricalReplacementAsync(PayslipDocument previous, Guid requestId, string? reason)
	{
		var repeated = await documents.FindAsync(x => x.SalarySlipId == previous.SalarySlipId && x.RequestId == requestId);
		if (repeated is not null && (repeated.ReplacesDocumentId != previous.Id || repeated.ReplacementReason != reason?.Trim() ||
			previous.CorrectionBasisVersion.HasValue || previous.CorrectionBasisJson is not null || repeated.CorrectionBasisVersion.HasValue ||
			repeated.GetProperty<bool>(PayslipCommandReceipts.RequiredReceiptProperty)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		return repeated;
	}

	internal async Task<PayslipDocument> ReplaceFactsAsync(SalarySlip slip, PayslipDocument previous, Guid requestId, string reason,
		PayslipDocument? historical, Func<Task>? ensureNoPendingCorrectionAsync)
	{
		if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000 || requestId == Guid.Empty ||
			slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		ValidateDocumentBasis(previous);
		if (ensureNoPendingCorrectionAsync is not null) await ensureNoPendingCorrectionAsync();
		if (historical is not null) return historical;
		if ((await GetCurrentAsync(slip.Id)).Id != previous.Id) throw new BusinessException(HRErrorCodes.PayslipConflict);
		var employee = employeeBatch?.GetValueOrDefault(slip.EmployeeId) ?? await employees.GetAsync(slip.EmployeeId, includeDetails: false);
		var details = bankBatch == null ? await payrollDetails.GetByEmployeeIdAsync(slip.EmployeeId) : bankBatch.GetValueOrDefault(slip.EmployeeId);
		var school = await EnsureSchoolConfiguredAsync();
		var dto = ReadFacts(previous, SalarySlipStatus.Finalized);
		dto.NetPayInWords = IndianCurrencyWords.Format(dto.NetSalary);
		dto.EmployeeName = employee.EmployeeName;
		dto.EmployeeCode = employee.EmployeeCode;
		dto.Department = employee.Department;
		dto.Designation = employee.Designation;
		dto.DateOfJoining = employee.DateOfJoining;
		dto.BankName = details?.BankName;
		dto.MaskedAccountNumber = SalarySlipProjectionFormatting.MaskAccountNumber(details?.AccountNumber);
		dto.IfscCode = details?.IfscCode;
		// Statutory identities remain calculated payroll evidence, rather than today's enrollment.
		dto.DocumentId = GuidGenerator.Create();
		dto.DocumentRevision = previous.Revision + 1;
		dto.ProcessedDate = Clock.Now;
		dto.SlipNumber = $"PS-{slip.Id:N}-R{dto.DocumentRevision}";
		var model = await PrepareModelAsync(dto, school);
		var document = new PayslipDocument(dto.DocumentId.Value, slip.TenantId, slip.Id, slip.EmployeeId, slip.MonthYear,
			dto.DocumentRevision.Value, dto.ProcessedDate, CurrentUser.Id, JsonSerializer.Serialize(dto), pdfService.Generate(model),
			previous.Id, reason, requestId, previous.CorrectionBasisVersion, previous.CorrectionBasisJson);
		document.SetProperty(PayslipCommandReceipts.RequiredReceiptProperty, true);
		await documents.InsertAsync(document);
		if (school.AutomaticEmail) await deliveryQueue.QueueAsync(document, document.Id, automatic: true);
		return document;
	}

	internal static FrozenPayrollAttendanceBasis? ValidateDocumentBasis(PayslipDocument document)
	{
		var basis = FrozenPayrollAttendanceBasis.Read(document.CorrectionBasisVersion, document.CorrectionBasisJson);
		if (basis is not null && (basis.EmployeeId != document.EmployeeId || basis.TenantId != document.TenantId ||
			basis.Month != document.MonthYear || basis.RootSourceDocumentId is null ||
			(document.Revision == 1) != (basis.RootSourceDocumentId == document.Id)))
			throw new BusinessException(HRErrorCodes.PayslipDocumentInvalid);
		return basis;
	}

	internal async Task<PayslipPdfModel> PrepareModelAsync(SalarySlipDto dto, PayslipSettings school)
	{
		if (!CurrentTenant.Id.HasValue || school.TenantId != CurrentTenant.Id)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var options = school.GetPresentation();
		options = options with { LogoBlobName = null };
		var details = cachedIdentity ??= await identity.ReadAsync();
		if (string.IsNullOrWhiteSpace(details.Name) || string.IsNullOrWhiteSpace(details.Address))
			throw new BusinessException(HRErrorCodes.PayslipSchoolDetailsRequired);
		if (!logoLoaded) { cachedLogo = await identity.LogoAsync(); logoLoaded = true; }
		var logo = cachedLogo;
		dto.Presentation = new(school.PresentationVersionId, details.Name, details.Address, options,
			logo == null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(logo)));
		return SalarySlipProjection.ToPdfModel(dto, details.Name) with { InstituteAddress = details.Address, LogoBytes = logo };
	}

	public async Task<PayslipSettings> EnsureSchoolConfiguredAsync()
	{
		var tenantId = CurrentTenant.Id;
		if (cachedSchool is { } cached && cached.TenantId == tenantId) return cached;
		cachedIdentity = null;
		cachedLogo = null;
		logoLoaded = false;
		return cachedSchool = await settings.FindAsync(x => x.TenantId == tenantId)
			?? throw new BusinessException(HRErrorCodes.PayslipSchoolDetailsRequired);
	}

	public static SalarySlipDto ReadFacts(PayslipDocument document, SalarySlipStatus status)
	{
		var facts = JsonSerializer.Deserialize<SalarySlipDto>(document.FactsJson)
			?? throw new BusinessException(HRErrorCodes.PayslipDocumentInvalid);
		facts.Status = status;
		return facts;
	}
}
