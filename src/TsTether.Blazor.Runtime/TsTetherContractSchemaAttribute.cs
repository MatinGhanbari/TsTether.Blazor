namespace TsTether.Blazor.Runtime;

/// <summary>
/// Carries the canonical JSON contract schema emitted by <c>TsTether.Blazor.Generator</c>
/// for consumption by the build-time TypeScript declaration emitter (<c>TsTether.Blazor.DtsGen</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class TsTetherContractSchemaAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of <see cref="TsTetherContractSchemaAttribute"/>.
    /// </summary>
    /// <param name="json">Canonical serialized JSON contract schema.</param>
    public TsTetherContractSchemaAttribute(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        Json = json;
    }

    /// <summary>
    /// Gets the canonical serialized JSON contract schema.
    /// </summary>
    public string Json { get; }
}
