using CoreIdml.Dom;

namespace CoreIdml;

public sealed partial class IdmlDocument
{
    /// <summary>Conditional text: the document's conditions and condition sets (see <see cref="ConditionCatalog"/>).</summary>
    public ConditionCatalog Conditions => new(this);
}
