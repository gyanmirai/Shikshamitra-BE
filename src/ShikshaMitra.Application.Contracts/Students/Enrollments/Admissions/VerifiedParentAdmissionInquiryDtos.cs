using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using FluentValidation;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class VerifiedParentAdmissionInquiryContextInput
{
	[Required] public Guid AdmissionOfferingId { get; set; }
	[Required, StringLength(32)] public string GuardianPhone { get; set; } = string.Empty;
	[EmailAddress, StringLength(256)] public string? GuardianEmail { get; set; }
	[RegularExpression("^(father|mother|guardian)$")] public string? ParentRelationship { get; set; }
}

public class VerifiedParentAdmissionInquiryContextDto
{
	public List<VerifiedParentAdmissionInquiryChildDto> Children { get; set; } = [];
}

public class VerifiedParentAdmissionInquiryChildDto
{
	public Guid StudentId { get; set; }
	public string StudentName { get; set; } = string.Empty;
	public string Relationship { get; set; } = string.Empty;
}

public class SubmitVerifiedParentAdmissionInquiryDto : SubmitPublicAdmissionInquiryDto
{
	[Required] public Guid SiblingStudentId { get; set; }
}

public class SubmitVerifiedParentAdmissionInquiryDtoValidator : AbstractValidator<SubmitVerifiedParentAdmissionInquiryDto>
{
	public SubmitVerifiedParentAdmissionInquiryDtoValidator()
	{
		RuleFor(input => input.RequestId).NotNull().NotEqual(Guid.Empty);
		RuleFor(input => input.SiblingStudentId).NotEmpty();
		RuleFor(input => input.GuardianPhone).NotEmpty().MaximumLength(32);
	}
}
