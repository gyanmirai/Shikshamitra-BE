using System;

namespace ShikshaMitra.HR.Employees;

[Serializable]
public class GuidCacheItem
{
	public Guid Value { get; set; }

	public GuidCacheItem() { }

	public GuidCacheItem(Guid value) => Value = value;
}
