using Volo.Abp;

namespace ShikshaMitra.Students.Records;

internal static class StudentRecordReportFormats
{
	internal const string Pdf = "pdf";
	internal const string Excel = "excel";

	internal static bool UsesPrintLayout(string reportType) => reportType is
		StudentOperationalReportTypes.AddressLabels or StudentOperationalReportTypes.DetailForm;

	internal static string Default(string reportType) => UsesPrintLayout(reportType) ? Pdf : Excel;

	internal static void Validate(string? format)
	{
		if (format is not (null or Pdf or Excel)) throw new BusinessException("Students:Records:InvalidReport");
	}

	internal static string Resolve(string reportType, string? format)
	{
		Validate(format);
		return format ?? Default(reportType);
	}

	internal static string Extension(string format) => format == Pdf ? "pdf" : "xlsx";

	internal static string ContentType(string format) => format == Pdf
		? "application/pdf"
		: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
}
