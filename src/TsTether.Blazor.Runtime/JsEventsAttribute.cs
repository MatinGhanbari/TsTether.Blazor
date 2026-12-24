namespace TsTether.Blazor.Runtime;

/// <summary>
/// Marks a C# interface as a JavaScript-to-.NET callback contract for <c>TsTether.Blazor.Generator</c>.
/// The generator emits an adapter class containing <c>[JSInvokable]</c> forwarding methods so components
/// never need to write <c>[JSInvokable]</c> manually or inherit from a base class.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class JsEventsAttribute : Attribute
{
    /// <summary>
    /// Gets or sets an optional TypeScript export/declaration name override.
    /// </summary>
    public string? Name { get; set; }
}
