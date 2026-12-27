using System;

namespace ShikshaMitra.Controllers;

/// <summary>Reject business and identity writes during a read operation. Audit logging remains independent.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ReadOnlyOperationAttribute : Attribute;