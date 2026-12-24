using System.Text;

namespace TsTether.Blazor.Generator;

/// <summary>
/// Minimal deterministic JSON writer for netstandard2.0 (zero external dependencies).
/// </summary>
internal static class JsonSchemaWriter
{
    public static string WriteSchema(ContractModel model, string? pairedEventsExportName, string? pairedEventsFullTypeName)
    {
        var sb = new StringBuilder(512);
        sb.Append('{');
        AppendProp(sb, "version", first: true);
        sb.Append('1');

        AppendStringProp(sb, "kind", model.Kind);
        AppendStringProp(sb, "interfaceName", model.InterfaceName);
        AppendStringProp(sb, "fullTypeName", model.FullTypeName);
        AppendStringProp(sb, "exportName", model.ExportName);
        AppendNullableStringProp(sb, "modulePath", model.ModulePath);
        AppendNullableStringProp(sb, "pairedEventsName", pairedEventsExportName);
        AppendNullableStringProp(sb, "pairedEventsInterface", pairedEventsFullTypeName);

        AppendProp(sb, "methods");
        sb.Append('[');
        for (var i = 0; i < model.Methods.Length; i++)
        {
            if (i > 0) sb.Append(',');
            var m = model.Methods[i];
            sb.Append('{');
            AppendStringProp(sb, "name", m.JsName, first: true);
            AppendStringProp(sb, "returnType", m.TsReturnType);
            AppendNullableStringProp(sb, "returnDoc", m.ReturnDoc);
            AppendProp(sb, "parameters");
            sb.Append('[');
            var paramWritten = 0;
            for (var p = 0; p < m.Parameters.Length; p++)
            {
                var param = m.Parameters[p];
                if (param.IsCancellationToken) continue;
                if (paramWritten++ > 0) sb.Append(',');
                sb.Append('{');
                AppendStringProp(sb, "name", param.JsName, first: true);
                AppendStringProp(sb, "type", param.TsType);
                AppendNullableStringProp(sb, "doc", param.Doc);
                sb.Append('}');
            }

            sb.Append(']');
            sb.Append('}');
        }

        sb.Append(']');

        AppendProp(sb, "types");
        sb.Append('[');
        for (var i = 0; i < model.Types.Length; i++)
        {
            if (i > 0) sb.Append(',');
            var t = model.Types[i];
            sb.Append('{');
            AppendStringProp(sb, "kind", t.Kind, first: true);
            AppendStringProp(sb, "name", t.Name);
            AppendProp(sb, "isStringEnum");
            sb.Append(t.IsStringEnum ? "true" : "false");

            AppendProp(sb, "enumValues");
            sb.Append('[');
            for (var v = 0; v < t.EnumValues.Length; v++)
            {
                if (v > 0) sb.Append(',');
                AppendString(sb, t.EnumValues[v]);
            }

            sb.Append(']');

            AppendProp(sb, "members");
            sb.Append('[');
            for (var mem = 0; mem < t.Members.Length; mem++)
            {
                if (mem > 0) sb.Append(',');
                var member = t.Members[mem];
                sb.Append('{');
                AppendStringProp(sb, "name", member.Name, first: true);
                AppendStringProp(sb, "type", member.TsType);
                AppendProp(sb, "optional");
                sb.Append(member.Optional ? "true" : "false");
                AppendNullableStringProp(sb, "doc", member.Doc);
                sb.Append('}');
            }

            sb.Append(']');
            sb.Append('}');
        }

        sb.Append(']');
        sb.Append('}');
        return sb.ToString();
    }

    public static string ToCSharpStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length + 16);
        AppendString(sb, value);
        return sb.ToString();
    }

    private static void AppendProp(StringBuilder sb, string name, bool first = false)
    {
        if (!first) sb.Append(',');
        AppendString(sb, name);
        sb.Append(':');
    }

    private static void AppendStringProp(StringBuilder sb, string name, string value, bool first = false)
    {
        AppendProp(sb, name, first);
        AppendString(sb, value);
    }

    private static void AppendNullableStringProp(StringBuilder sb, string name, string? value, bool first = false)
    {
        AppendProp(sb, name, first);
        if (value is null)
        {
            sb.Append("null");
        }
        else
        {
            AppendString(sb, value);
        }
    }

    private static void AppendString(StringBuilder sb, string value)
    {
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < ' ')
                    {
                        sb.Append("\\u");
                        sb.Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                    break;
            }
        }

        sb.Append('"');
    }
}
