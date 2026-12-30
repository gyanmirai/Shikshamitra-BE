using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Validates the original attendance basis through all document revisions.</summary>
public class PayslipCorrectionEvidence(
	IRepository<PayslipDocument, Guid> documents,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal static void EnsureCorrectionSource(PayslipCorrection correction, PayslipDocument source, FrozenPayrollAttendanceBasis? basis)
	{
		if (source.Id != correction.SourceDocumentId || source.TenantId != correction.TenantId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		if (source.EmployeeId != correction.EmployeeId || source.SalarySlipId != correction.SalarySlipId ||
			source.MonthYear != correction.SourceMonth || source.CorrectionBasisVersion != correction.CorrectionBasisVersion ||
			basis is not null && !SameBasis(basis, ReadCorrectionBasis(correction)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
	}

	internal async Task<FrozenPayrollAttendanceBasis?> ReadDocumentBasisAsync(PayslipDocument document, bool exactReplay = false)
	{
		try { return await ReadIssuedBasisAsync(PayslipDocumentBasisEvidence.FromDocument(document)); }
		catch (BusinessException) when (exactReplay) { throw new BusinessException(HRErrorCodes.PayslipConflict); }
	}

	internal async Task<PayslipDocumentBasisEvidence?> FindDocumentBasisAsync(Guid documentId)
	{
		var query = await documents.GetQueryableAsync();
		return await queries.FirstOrDefaultAsync(query.Where(x => x.Id == documentId)
			.Select(x => new PayslipDocumentBasisEvidence(x.Id, x.TenantId, x.SalarySlipId, x.EmployeeId,
				x.MonthYear, x.Revision, x.CorrectionBasisVersion, x.CorrectionBasisJson)));
	}

	internal async Task<FrozenPayrollAttendanceBasis?> ReadIssuedBasisAsync(PayslipDocumentBasisEvidence document)
	{
		var basis = PayslipIssuanceService.ValidateDocumentBasis(document);
		if (basis?.RootSourceDocumentId is Guid rootId && document.Id != rootId)
		{
			var root = await FindDocumentBasisAsync(rootId);
			if (root is null || root.Revision != 1 || root.SalarySlipId != document.SalarySlipId ||
				PayslipIssuanceService.ValidateDocumentBasis(root) is not { } original || !SameBasis(basis, original))
				throw new BusinessException(HRErrorCodes.PayslipDocumentInvalid);
		}
		return basis;
	}

	internal static FrozenPayrollAttendanceBasis ReadCorrectionBasis(PayslipCorrection correction)
	{
		var basis = FrozenPayrollAttendanceBasis.Read(correction.CorrectionBasisVersion, correction.OriginalAttendanceEvidenceJson);
		if (basis is null || basis.RootSourceDocumentId != correction.RootSourceDocumentId ||
			basis.EmployeeId != correction.EmployeeId || basis.TenantId != correction.TenantId || basis.Month != correction.SourceMonth ||
			basis.AcademicYearId != correction.AcademicYearId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		return basis;
	}

	internal static bool SameBasis(FrozenPayrollAttendanceBasis left, FrozenPayrollAttendanceBasis right) =>
		JsonElement.DeepEquals(JsonSerializer.SerializeToElement(left), JsonSerializer.SerializeToElement(right));
}
