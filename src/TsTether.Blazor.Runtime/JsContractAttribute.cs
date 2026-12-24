namespace TsTether.Blazor.Runtime;

/// <summary>
/// Marks a C# interface as a typed JavaScript module contract for <c>TsTether.Blazor.Generator</c>.
/// The generator emits a composition-based client wrapper over <see cref="JsInstance"/>,
/// an interop startup factory, and contract metadata used to generate TypeScript declarations.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class JsContractAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the optional relative path to the colocated TypeScript module (for example, <c>"Components/Chart.razor.ts"</c>).
    /// </summary>
    public string? ModulePath { get; set; }

    /// <summary>
    /// Gets or sets an optional TypeScript export/declaration name override.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets an optional paired callback interface decorated with <see cref="JsEventsAttribute"/>.
    /// When omitted, the generator pairs matching <c>I&lt;Base&gt;Js</c> and <c>I&lt;Base&gt;Events</c> interfaces in the same namespace.
    /// </summary>
    public Type? EventsType { get; set; }
}
