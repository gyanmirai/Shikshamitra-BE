namespace ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;

public static class ConcessionTypeErrorCodes
{
	public const string DuplicateName = "Finance:ConcessionType:010001";
	public const string CannotArchiveInUse = "Finance:ConcessionType:CannotArchiveInUse";
	public const string CannotDeleteInUse = "Finance:ConcessionType:010002";
	public const string Inactive = "Finance:ConcessionType:010003";
	public const string InvalidDocument = "Finance:ConcessionType:010004";
	public const string FileTooLarge = "Finance:ConcessionType:010005";
	public const string InvalidFileFormat = "Finance:ConcessionType:010006";
	public const string DocumentDefinitionsLocked = "Finance:ConcessionType:010007";
	public const string DeactivationReasonRequired = "Finance:ConcessionType:010008";
	public const string ActiveCannotBeDeleted = "Finance:ConcessionType:010009";
}
