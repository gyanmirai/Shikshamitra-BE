using System.Threading.Tasks;
using System.Collections.Generic;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionApplicationNumberingRepository
{
	Task LockAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application);
	Task LockInquiryModeAsync(bool shared);
	Task<AdmissionApplicationNumberingRule?> GetCurrentAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application);
	Task<AdmissionApplicationNumberingRule?> GetScopeRuleAsync(AdmissionReferenceKind kind, EducationBoardType? boardType);
	Task<List<AdmissionApplicationNumberingRule>> GetHistoryAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application);
	Task<bool> HasIssuedAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application, EducationBoardType? boardType = null);
	Task InsertRuleAsync(AdmissionApplicationNumberingRule rule);
	Task<long> TakeNextAsync(AdmissionApplicationNumberingRule rule, string scopeKey, string yearText);
	Task<long> PeekNextAsync(AdmissionApplicationNumberingRule rule, string scopeKey, string yearText);
	Task<bool> NumberExistsAsync(string number, AdmissionReferenceKind kind = AdmissionReferenceKind.Application);
}
