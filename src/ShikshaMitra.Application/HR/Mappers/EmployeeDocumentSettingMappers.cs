using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Employees.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class DocumentSettingToDocumentSettingDtoMapper : MapperBase<DocumentSetting, DocumentSettingDto>
{
	public override partial DocumentSettingDto Map(DocumentSetting source);

	public override partial void Map(DocumentSetting source, DocumentSettingDto destination);
}

public sealed class CreateUpdateDocumentSettingDtoToDocumentSettingMapper : MapperBase<CreateUpdateDocumentSettingDto, DocumentSetting>
{
	public override DocumentSetting Map(CreateUpdateDocumentSettingDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateDocumentSettingDto source, DocumentSetting destination)
	{
		SetDocumentName(destination, source.DocumentName);
		SetDocumentSize(destination, source.DocumentSize);
		SetIsRequired(destination, source.IsRequired);
		SetDocumentTypes(destination, source.DocumentTypes?.ToList() ?? []);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DocumentName")]
	private static extern void SetDocumentName(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DocumentSize")]
	private static extern void SetDocumentSize(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, Single value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsRequired")]
	private static extern void SetIsRequired(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DocumentTypes")]
	private static extern void SetDocumentTypes(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, List<global::ShikshaMitra.Common.DocumentType> value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern DocumentSetting CreateDestination();
}
