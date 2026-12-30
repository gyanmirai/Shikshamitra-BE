using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Finance.Fees.Collections;

public class LateFeeAdmissionDateReader(
	IRepository<AdmissionApplication, Guid> applications,
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionCycle, Guid> cycles,
	AdmissionJoiningDateReader joiningDates,
	IAsyncQueryableExecuter executer) : ILateFeeAdmissionDateReader, ITransientDependency
{
	public async Task<IReadOnlyDictionary<LateFeeAdmissionDateKey, DateTime?>> ReadManyAsync(
		IReadOnlyCollection<LateFeeAdmissionDateKey> sources, Guid academicYearId)
	{
		var result = sources.Distinct().ToDictionary(source => source, _ => (DateTime?)null);
		if (result.Count == 0) return result;
		var applicationIds = result.Keys.Where(source => source.ApplicationId.HasValue)
			.Select(source => source.ApplicationId!.Value).Distinct().ToArray();
		var studentIds = result.Keys.Where(source => !source.ApplicationId.HasValue && source.StudentId.HasValue)
			.Select(source => source.StudentId!.Value).Distinct().ToArray();
		if (applicationIds.Length == 0 && studentIds.Length == 0) return result;
		var applicationQuery = await applications.GetQueryableAsync();
		var offeringQuery = await offerings.GetQueryableAsync();
		var cycleQuery = await cycles.GetQueryableAsync();
		var matches = await executer.ToListAsync(from application in applicationQuery
			join offering in offeringQuery on application.AdmissionOfferingId equals offering.Id
			join cycle in cycleQuery on offering.AdmissionCycleId equals cycle.Id
			where cycle.AcademicYearId == academicYearId &&
				(Enumerable.Contains(applicationIds, application.Id) ||
				 application.StudentId.HasValue && Enumerable.Contains(studentIds, application.StudentId.Value) ||
				 application.EnrolledStudentId.HasValue && Enumerable.Contains(studentIds, application.EnrolledStudentId.Value))
			select application);
		var byApplication = matches.ToLookup(application => application.Id);
		var byStudent = matches.SelectMany(application => new[] { application.StudentId, application.EnrolledStudentId }
			.Where(id => id.HasValue).Distinct().Select(id => (StudentId: id!.Value, Application: application)))
			.ToLookup(pair => pair.StudentId, pair => pair.Application);
		var matchedSources = new Dictionary<LateFeeAdmissionDateKey, AdmissionApplication>();
		foreach (var source in result.Keys)
		{
			var candidates = source.ApplicationId is { } applicationId ? byApplication[applicationId]
				: source.StudentId is { } studentId ? byStudent[studentId] : [];
			var matching = candidates.ToList();
			if (matching.Count > 1) throw new BusinessException(AssignmentErrorCodes.SourceUnavailable);
			if (matching.Count == 1) matchedSources.Add(source, matching[0]);
		}
		var dates = await joiningDates.ReadManyAsync(matchedSources.Values.DistinctBy(application => application.Id).ToList());
		foreach (var (source, application) in matchedSources)
		{
			var joining = dates[application.Id];
			if (joining.Error != null) throw joining.Error;
			result[source] = joining.Date?.Date;
		}
		return result;
	}
}
