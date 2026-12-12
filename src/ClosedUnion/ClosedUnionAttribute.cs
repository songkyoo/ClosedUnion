using System.Diagnostics;

namespace Macaron.Union;

[Conditional("SOURCE_GENERATOR_ONLY")]
[AttributeUsage(validOn: AttributeTargets.Class, Inherited = false)]
public sealed class ClosedUnionAttribute : Attribute
{
    public string? FactorySuffix { get; set; }

    public bool CacheEmptyCases { get; set; } = true;
}
