using System.Text.Json.Serialization;

namespace TsTether.Blazor.DtsGen;

internal sealed class ContractSchemaDto
{
    [JsonPropertyName("version")]
    public int Version { get; set; }

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("interfaceName")]
    public string InterfaceName { get; set; } = string.Empty;

    [JsonPropertyName("fullTypeName")]
    public string FullTypeName { get; set; } = string.Empty;

    [JsonPropertyName("exportName")]
    public string ExportName { get; set; } = string.Empty;

    [JsonPropertyName("modulePath")]
    public string? ModulePath { get; set; }

    [JsonPropertyName("pairedEventsName")]
    public string? PairedEventsName { get; set; }

    [JsonPropertyName("pairedEventsInterface")]
    public string? PairedEventsInterface { get; set; }

    [JsonPropertyName("methods")]
    public List<MethodSchemaDto> Methods { get; set; } = [];

    [JsonPropertyName("types")]
    public List<TypeSchemaDto> Types { get; set; } = [];
}

internal sealed class MethodSchemaDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("returnType")]
    public string ReturnType { get; set; } = string.Empty;

    [JsonPropertyName("returnDoc")]
    public string? ReturnDoc { get; set; }

    [JsonPropertyName("parameters")]
    public List<ParameterSchemaDto> Parameters { get; set; } = [];
}

internal sealed class ParameterSchemaDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}

internal sealed class TypeSchemaDto
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("isStringEnum")]
    public bool IsStringEnum { get; set; }

    [JsonPropertyName("enumValues")]
    public List<string> EnumValues { get; set; } = [];

    [JsonPropertyName("members")]
    public List<MemberSchemaDto> Members { get; set; } = [];
}

internal sealed class MemberSchemaDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("optional")]
    public bool Optional { get; set; }

    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
