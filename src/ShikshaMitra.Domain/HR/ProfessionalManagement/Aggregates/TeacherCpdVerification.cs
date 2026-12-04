using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class TeacherCpdVerification : TeacherPilotRecord
{
	public Guid ClaimId { get; private set; }
	public Guid? SupersedesId { get; private set; }
	public Guid DecidedBy { get; private set; }
	public DateTimeOffset DecidedAt { get; private set; }
	public TeacherCpdStatus Decision { get; private set; }
	public int? VerifiedAttendanceMinutes { get; private set; }
	public int CreditedMinutes { get; private set; }
	public TeacherCpdChannel? Channel { get; private set; }
	public TeacherCpdDomain? Domain { get; private set; }
	public string ProfileReference { get; private set; } = "";
	public string Note { get; private set; } = "";
	public string EvidenceReference { get; private set; } = "";

	protected TeacherCpdVerification() { }
	internal TeacherCpdVerification(Guid id, Guid tenant, Guid claimId, int revision, Guid? supersedesId, Guid actor,
		DateTimeOffset now, TeacherCpdStatus decision, int? attendance, int credit, TeacherCpdChannel? channel,
		TeacherCpdDomain? domain, string profileReference, string note, string evidenceReference) : base(id, tenant)
	{
		ClaimId = claimId;
		Revision = revision;
		SupersedesId = supersedesId;
		DecidedBy = actor;
		DecidedAt = now;
		Decision = decision;
		VerifiedAttendanceMinutes = attendance;
		CreditedMinutes = credit;
		Channel = channel;
		Domain = domain;
		ProfileReference = profileReference;
		Note = note;
		EvidenceReference = evidenceReference;
	}
}
