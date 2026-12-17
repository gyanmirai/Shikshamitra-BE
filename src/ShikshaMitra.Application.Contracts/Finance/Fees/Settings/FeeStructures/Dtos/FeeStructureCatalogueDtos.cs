using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using ShikshaMitra.Finance.Fees.Collections;

namespace ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;

public class FeeStructureSummaryDto
{
 public Guid Id { get; set; }
 public string Name { get; set; } = string.Empty;
 public FeeStructureStatus Status { get; set; }
 public string ConcurrencyStamp { get; set; } = string.Empty;
 public int RevisionNumber { get; set; }
	public Guid RevisionRootId { get; set; }
 public bool IsClassDefault { get; set; }
}

public class FeeStructureClassDefaultRequest
{
 /// <summary>The published structure to preselect. A null value is rejected.</summary>
 [JsonRequired]
 public Guid? StructureId { get; set; }

 /// <summary>The effective class default when the action was chosen.</summary>
 [JsonRequired]
 public Guid? ExpectedStructureId { get; set; }
}

public class FeeStructureCatalogueDto
{
 public List<FeeStructurePolicyOptionDto> Policies { get; set; } = [];
 public List<FeeStructureTermOptionDto> Terms { get; set; } = [];
}
