using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.Finance.Fees.Collections;

/// <summary>Canonical Admission-owned joining date for assignments without captured date evidence.</summary>
public interface ILateFeeAdmissionDateReader
{
	Task<IReadOnlyDictionary<LateFeeAdmissionDateKey, DateTime?>> ReadManyAsync(
		IReadOnlyCollection<LateFeeAdmissionDateKey> sources, Guid academicYearId);
}

public readonly record struct LateFeeAdmissionDateKey(Guid? StudentId, Guid? ApplicationId);
