using Wasmtime.SourceGenerator.Models;

namespace Wasmtime.SourceGenerator.Generators.Host;

public class VariantHostWriter(WitPackageNameVersion package, string name, EquatableArray<WitVariantCase> cases) : TypeHostWriter(WitTypeKind.Variant)
{
    private bool HasPayloads => cases.Any(c => c.Type != null);

    /// <inheritdoc />
    public override void WriteCSharpType(IndentedStringBuilder sb, ITypeContainerResolver resolver)
    {
        sb.Append("global::");
        package.PackageName.WritePath(sb);
        sb.Append('.').Append(name);
    }

    /// <inheritdoc />
    public override void WriteResultGetterInitializer(IndentedStringBuilder sb, string paramName, int index,
        ITypeContainerResolver resolver)
    {
        if (HasPayloads)
        {
            // For variants with payloads, create a temp variable using ToVariantRaw to avoid string allocation
            var safeName = $"{paramName}_{index}".ToSafeVariable();
            sb.Append("var varRaw_").Append(safeName).Append(" = ").Append(paramName).Append("[").Append(index).AppendLine("].ToVariantRaw();");

            // Build the variant struct from discriminant + payload
            WriteCSharpType(sb, resolver);
            sb.Append(" varVal_").Append(safeName).AppendLine(";");
            WriteVariantStructConstruction(sb, $"varRaw_{safeName}", $"varVal_{safeName}", resolver);
        }
    }

    /// <inheritdoc />
    public override void WriteResultGetter(IndentedStringBuilder sb, string paramName, int index,
        ITypeContainerResolver resolver)
    {
        if (HasPayloads)
        {
            var safeName = $"{paramName}_{index}".ToSafeVariable();
            sb.Append("varVal_").Append(safeName);
        }
        else
        {
            WriteValueGetter(sb, $"{paramName}[{index}]", $"{paramName}_{index}", resolver);
        }
    }

    /// <inheritdoc />
    public override void WriteValueGetter(IndentedStringBuilder sb, string paramName, string uniqueName,
        ITypeContainerResolver resolver)
    {
        if (!HasPayloads)
        {
            // Simple enum variant — use the enum helper FromByteVector with raw discriminant (no string allocation)
            sb.Append("global::");
            package.PackageName.WritePath(sb);
            sb.Append('.').Append(name).Append("Helper.FromByteVector(");
            sb.Append(paramName).Append(".ToVariantRaw().Discriminant)");
        }
        else
        {
            // Reference the variable created by WriteValueGetterInitializer
            sb.Append(uniqueName);
        }
    }

    /// <inheritdoc />
    public override void WriteValueGetterInitializer(IndentedStringBuilder sb, string paramName, string uniqueName,
        ITypeContainerResolver resolver)
    {
        if (HasPayloads)
        {
            sb.Append("var varRaw_").Append(uniqueName).Append(" = ").Append(paramName).AppendLine(".ToVariantRaw();");
            WriteCSharpType(sb, resolver);
            sb.Append(" ").Append(uniqueName).AppendLine(";");
            WriteVariantStructConstruction(sb, $"varRaw_{uniqueName}", uniqueName, resolver);
        }
    }

    /// <inheritdoc />
    protected override void WriteCreateComponentValue(IndentedStringBuilder sb, string paramKey,
        ITypeContainerResolver resolver, bool externallyOwned)
    {
        if (!HasPayloads)
        {
            sb.Append("global::Wasmtime.ComponentValue.CreateVariant(");
            sb.Append("global::");
            package.PackageName.WritePath(sb);
            sb.Append('.').Append(name).Append("Helper.ToByteVector(");
            sb.Append(paramKey).Append("), null, copyDiscriminant: true)");
        }
        else
        {
            // Switch on the C# discriminant to build the matching native variant.
            sb.Append('(').Append(paramKey).AppendLine(".Discriminant switch");
            sb.AppendLine("{");
            sb.IncrementIndent();

            foreach (var caseItem in cases)
            {
                var caseName = StringUtils.GetName(caseItem.Name);
                WriteCSharpType(sb, resolver);
                sb.Append(".Case.").Append(caseName).Append(" => global::Wasmtime.ComponentValue.CreateVariant(\"")
                    .Append(caseItem.Name).Append("\", ");

                if (caseItem.Type != null)
                {
                    sb.Append("(global::Wasmtime.ComponentValue?)(");
                    // externallyOwned: true — Wasmtime frees a payload whole, so it must not hold the names we keep.
                    caseItem.Type.HostWriter.WriteComponentValue(sb, $"{paramKey}.{caseName}Payload", ignoreDispose: true, resolver, externallyOwned: true);
                    sb.Append(')');
                }
                else
                {
                    sb.Append("(global::Wasmtime.ComponentValue?)null");
                }

                sb.AppendLine("),");
            }

            sb.Append("_ => throw new global::System.InvalidOperationException(\"Unknown variant case for ");
            WriteCSharpType(sb, resolver);
            sb.AppendLine("\")");
            sb.DecrementIndent();
            sb.Append("})");
        }
    }

    private void WriteVariantStructConstruction(
        IndentedStringBuilder sb,
        string rawVarName,
        string resultVarName,
        ITypeContainerResolver resolver)
    {
        // rawVarName is a (ByteVector Discriminant, ComponentValue? Payload) tuple
        // resultVarName is the target variant struct variable
        // Compare ByteVector discriminant against pre-allocated constants to avoid string allocation.

        var discVar = $"{rawVarName}.Discriminant";

        foreach (var caseItem in cases)
        {
            var caseName = StringUtils.GetName(caseItem.Name);

            sb.Append("if (").Append(discVar).Append(".Equals(global::Wit.Constants.").Append(caseName).AppendLine("))");
            sb.AppendLine("{");
            sb.IncrementIndent();

            if (caseItem.Type != null)
            {
                sb.Append(resultVarName).Append(" = ");
                WriteCSharpType(sb, resolver);
                sb.Append(".Create").Append(caseName).Append("(");
                var payloadExpr = $"{rawVarName}.Payload!.Value";
                caseItem.Type.HostWriter.WriteValueGetter(sb, payloadExpr, payloadExpr, resolver);
                sb.AppendLine(");");
            }
            else
            {
                sb.Append(resultVarName).Append(" = ");
                WriteCSharpType(sb, resolver);
                sb.Append(".Create").Append(caseName).AppendLine("();");
            }

            sb.DecrementIndent();
            sb.AppendLine("}");
            sb.Append("else ");
        }

        // Final else: unknown discriminant
        sb.AppendLine();
        sb.AppendLine("{");
        sb.IncrementIndent();
        sb.Append("throw new global::System.InvalidOperationException($\"Unknown variant discriminant: {").Append(discVar).AppendLine(".GetString()}\");");
        sb.DecrementIndent();
        sb.AppendLine("}");
    }
}
