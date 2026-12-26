using System.Globalization;
using System.Reflection;
using System.Text;
using CuiSharp.Hosting;

namespace CuiSharp.Tests;

/// <summary>
/// The public surface is a contract: everything a consumer can call or inherit from is listed in
/// <c>docs/API-SURFACE.txt</c>, and this test fails when the two disagree. That makes
/// an accidental new public type, or a generated wrapper that quietly changed shape,
/// a red build with a one-line diff to review — which is what a pre-1.0 library needs
/// before it starts making promises.
/// <para>
/// The file lists the public and protected API of every shipped assembly — the core library,
/// the browser contract and <c>CuiSharp.Testing</c> — one line per type and per member, in a
/// C#-like reading form: fully qualified types, parameter names and defaults, enum and constant
/// values, operator and accessor declarations with the visibility they really have, generic
/// constraints, and the <c>ref</c>/<c>readonly</c> markers that say what a value type is.
/// Compiler plumbing is not API, so it is left out: generated carriers, closures and fixed-buffer
/// helpers all carry angle brackets in their metadata names, and internal members never appear
/// because only public, protected and protected-internal declarations pass the filter.
/// </para>
/// <para>
/// Update it deliberately, after reading the diff:
/// <c>pwsh tools/api-surface.ps1</c>.
/// </para>
/// </summary>
public class PublicSurfaceTests
{
    private const string BaselineName = "api-surface.txt";
    [ThreadStatic] private static NullabilityInfoContext? _nulls;
    private static NullabilityInfoContext Nulls => _nulls ??= new();

    /// <summary>The shipped managed APIs in approval order: the library, its browser contract, its test harness.</summary>
    private static (string Name, Assembly Assembly)[] Shipped =>
    [
        ("CuiSharp", typeof(CuiApplication).Assembly),
        ("CuiSharp.Browser.Api", typeof(CuiSharp.Browser.CuiBrowserHost).Assembly),
        ("CuiSharp.Testing", typeof(CuiSharp.Testing.TestApp).Assembly),
    ];

    [Fact]
    public void ThePublicSurfaceMatchesTheCheckedInBaseline()
    {
        string baseline = BaselinePath();
        string actual = Surface();

        if (Environment.GetEnvironmentVariable("CUI_API_SURFACE") == "update")
        {
            File.WriteAllText(baseline, actual);
            return;
        }

        Assert.True(File.Exists(baseline), $"missing {BaselineName} next to the test assembly");
        string expected = File.ReadAllText(baseline).Replace("\r\n", "\n");

        if (expected == actual)
        {
            return;
        }

        // Point at the first difference instead of dumping several thousand lines.
        string[] want = expected.Split('\n');
        string[] got = actual.Split('\n');
        int at = 0;
        while (at < want.Length && at < got.Length && want[at] == got[at])
        {
            at++;
        }

        Assert.Fail(
            $"the public surface changed at {BaselineName}:{at + 1}\n" +
            $"- {Line(want, at)}\n" +
            $"+ {Line(got, at)}\n" +
            "If the change is intended, run: pwsh tools/api-surface.ps1");
    }

    /// <summary>
    /// Every public or protected type and member of every shipped assembly, one per line, sorted:
    /// a stable, reviewable list. Pure metadata reading — no native library is loaded.
    /// </summary>
    internal static string Surface()
    {
        StringBuilder sb = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach ((string name, Assembly assembly) in Shipped)
        {
            sb.Append("# assembly ").AppendLine(name);
            foreach (Type type in assembly.GetExportedTypes()
                         .Where(IsContractType)
                         .OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                if (type.FullName is not { } fullName || !seen.Add(fullName))
                {
                    continue;
                }

                sb.AppendLine(TypeLine(type));
                foreach (string member in Members(type).OrderBy(m => m, StringComparer.Ordinal))
                {
                    sb.AppendLine("  " + member);
                }
            }
        }

        return sb.ToString().Replace("\r\n", "\n");
    }

    /// <summary>
    /// Compiler plumbing is not API. Carriers for generated extension blocks, closures, state
    /// machines and fixed-buffer helpers all get angle brackets in their metadata names, whatever
    /// spelling a generator chooses, so the rule keys on the name shape rather than on any one
    /// carrier's identifier — renaming or removing a generator cannot smuggle one through.
    /// </summary>
    internal static bool IsContractType(Type type) => type.Name.IndexOf('<') < 0;

    private static string TypeLine(Type type)
    {
        if (type.IsEnum)
        {
            string flags = HasAttribute(type, "System.FlagsAttribute") ? " [flags]" : "";
            return $"public enum {Ref(type)} : {Ref(Enum.GetUnderlyingType(type))}{flags}";
        }

        if (IsDelegateType(type))
        {
            MethodInfo invoke = type.GetMethod("Invoke", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
            return $"public delegate {Ref(invoke.ReturnType)} {Ref(type)}({Parameters(invoke.GetParameters())})";
        }

        string kind = type.IsInterface ? "interface" : Kind(type);
        return $"public {KindModifiers(type, kind)}{kind} {Ref(type)}{BaseList(type)}{Constraints(type.GetGenericArguments())}";
    }

    private static string Kind(Type type)
    {
        if (type.IsValueType)
        {
            return IsRecordStruct(type) ? "record struct" : "struct";
        }

        return type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly) is not null
            ? "record"
            : "class";
    }

    private static string KindModifiers(Type type, string kind)
    {
        if (type.IsValueType)
        {
            string word = "";
            if (HasAttribute(type, "System.Runtime.CompilerServices.IsReadOnlyAttribute"))
            {
                word += "readonly ";
            }

            if (type.IsByRefLike)
            {
                word += "ref ";
            }

            return word;
        }

        if (type.IsInterface)
        {
            return "";
        }

        if (type.IsAbstract && type.IsSealed)
        {
            return "static ";
        }

        return type.IsAbstract ? "abstract " : type.IsSealed ? "sealed " : "";
    }

    private static string BaseList(Type type)
    {
        List<string> parts = [];
        if (type.BaseType is { } baseType && baseType != typeof(object) && baseType != typeof(ValueType)
            && baseType != typeof(Enum) && !IsDelegateType(baseType))
        {
            parts.Add(Ref(baseType));
        }

        foreach (Type iface in DeclaredInterfaces(type).OrderBy(i => i.FullName, StringComparer.Ordinal))
        {
            parts.Add(Ref(iface));
        }

        return parts.Count == 0 ? "" : " : " + string.Join(", ", parts);
    }

    /// <summary>The interfaces the declaration itself names, not the ones it inherits or extends.</summary>
    private static IEnumerable<Type> DeclaredInterfaces(Type type)
    {
        Type[] all = type.GetInterfaces();
        Type[] fromBase = type.BaseType?.GetInterfaces() ?? Type.EmptyTypes;
        return all.Where(i =>
            Array.IndexOf(fromBase, i) < 0 &&
            !all.Any(other => !ReferenceEquals(other, i) && i.IsAssignableFrom(other)));
    }

    private static IEnumerable<string> Members(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        if (type.IsEnum)
        {
            foreach (string name in Enum.GetNames(type).OrderBy(n => n, StringComparer.Ordinal))
            {
                yield return $"{name} = {Constant(type.GetField(name)!.GetRawConstantValue()!)}";
            }

            yield break;
        }

        if (IsDelegateType(type))
        {
            yield break;
        }

        foreach (PropertyInfo property in type.GetProperties(all))
        {
            if (PropertyLine(property) is { } line)
            {
                yield return line;
            }
        }

        foreach (EventInfo eventInfo in type.GetEvents(all))
        {
            if (EventLine(eventInfo) is { } line)
            {
                yield return line;
            }
        }

        foreach (FieldInfo field in type.GetFields(all))
        {
            if (field.Name.IndexOf('<') >= 0)
            {
                continue;
            }

            if (Visibility(field) is not { } vis)
            {
                continue;
            }

            if (field.IsLiteral)
            {
                yield return $"{vis} const {Ref(field.FieldType)} {field.Name} = {Constant(field.GetRawConstantValue()!)}";
            }
            else if (FixedBufferOf(field.FieldType) is (Type element, int length))
            {
                yield return $"{vis} fixed {Ref(element)} {field.Name}[{length}]";
            }
            else
            {
                string modifiers = (field.IsStatic ? "static " : "") + (field.IsInitOnly ? "readonly " : "");
                yield return $"{vis} {modifiers}field {Annotated(field.FieldType, Nulls.Create(field))} {field.Name}";
            }
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(all))
        {
            if (Visibility(constructor) is not { } vis)
            {
                continue;
            }

            yield return $"{vis} ctor({Parameters(constructor.GetParameters())})";
        }

        foreach (MethodInfo method in type.GetMethods(all))
        {
            if (method.Name.IndexOf('<') >= 0)
            {
                continue;
            }

            bool isOperator = method.Name.StartsWith("op_", StringComparison.Ordinal);
            if (method.IsSpecialName && !isOperator)
            {
                continue;
            }

            if (Visibility(method) is not { } vis)
            {
                continue;
            }

            yield return isOperator ? OperatorLine(method, vis) : MethodLine(method, vis);
        }
    }

    private static string? PropertyLine(PropertyInfo property)
    {
        // The accessor properties only surface public methods; the contract includes protected ones.
        MethodInfo? getter = property.GetGetMethod(true);
        MethodInfo? setter = property.GetSetMethod(true);
        string? getVis = getter is null ? null : Visibility(getter);
        string? setVis = setter is null ? null : Visibility(setter);
        string? mostVisible = getVis == "public" || setVis == "public" ? "public"
            : getVis == "protected internal" || setVis == "protected internal" ? "protected internal" : getVis ?? setVis;
        if (mostVisible is not { } vis)
        {
            return null;
        }

        List<string> accessors = [];
        if (getVis is not null)
        {
            accessors.Add(Accessor(getVis, vis, "get;"));
        }

        if (setVis is not null)
        {
            accessors.Add(Accessor(setVis, vis, IsInit(setter!) ? "init;" : "set;"));
        }

        string modifiers =
            MethodModifiers(getter ?? setter!) +
            ((HasAttribute(property, "System.Runtime.CompilerServices.RequiredMemberAttribute") ||
              setter is not null && HasAttribute(setter, "System.Runtime.CompilerServices.RequiredMemberAttribute")) ? "required " : "");
        string name = property.GetIndexParameters() is { Length: > 0 } index ? $"this[{Parameters(index)}]" : property.Name;
        NullabilityInfo nullability = setter is null && getter is not null ? Nulls.Create(getter.ReturnParameter) : Nulls.Create(property);
        return $"{vis} {modifiers}{Annotated(property.PropertyType, nullability)} {name} {{ {string.Join(" ", accessors)} }}";
    }

    private static string? EventLine(EventInfo eventInfo)
    {
        MethodInfo? add = eventInfo.GetAddMethod(true);
        MethodInfo? remove = eventInfo.GetRemoveMethod(true);
        if ((Visibility(add) ?? Visibility(remove)) is not { } vis)
        {
            return null;
        }

        return $"{vis} {(add?.IsStatic == true || remove?.IsStatic == true ? "static " : "")}event {Ref(eventInfo.EventHandlerType!)} {eventInfo.Name}";
    }

    private static string MethodLine(MethodInfo method, string vis)
    {
        string name = method.IsGenericMethod
            ? $"{method.Name}<{string.Join(", ", method.GetGenericArguments().Select(t => t.Name))}>"
            : method.Name;
        return $"{vis} {MethodModifiers(method)}{Annotated(method.ReturnType, Nulls.Create(method.ReturnParameter))} {name}({Parameters(method.GetParameters())}){Constraints(method.GetGenericArguments())}";
    }

    private static string MethodModifiers(MethodInfo method)
    {
        string word = method.IsStatic ? "static " : "";
        if (method.DeclaringType is not { IsInterface: true })
        {
            if (method.IsAbstract)
            {
                word += "abstract ";
            }
            else if (method.IsVirtual && method.GetBaseDefinition().DeclaringType != method.DeclaringType)
            {
                word += method.IsFinal ? "sealed override " : "override ";
            }
            else if (method.IsVirtual && !method.IsFinal)
            {
                word += "virtual ";
            }
        }

        if (!method.IsStatic && HasAttribute(method, "System.Runtime.CompilerServices.IsReadOnlyAttribute"))
        {
            word += "readonly ";
        }

        return word;
    }

    private static string OperatorLine(MethodInfo method, string vis)
    {
        string parameters = Parameters(method.GetParameters());
        if (method.Name == "op_Implicit")
        {
            return $"{vis} static implicit operator {Ref(method.ReturnType)}({parameters})";
        }

        if (method.Name == "op_Explicit")
        {
            return $"{vis} static explicit operator {Ref(method.ReturnType)}({parameters})";
        }

        return $"{vis} static {Ref(method.ReturnType)} operator {OperatorSymbol(method.Name)}({parameters})";
    }

    private static string OperatorSymbol(string name) => name switch
    {
        "op_Addition" => "+",
        "op_Subtraction" => "-",
        "op_Multiply" => "*",
        "op_Division" => "/",
        "op_Modulus" => "%",
        "op_BitwiseAnd" => "&",
        "op_BitwiseOr" => "|",
        "op_ExclusiveOr" => "^",
        "op_LeftShift" => "<<",
        "op_RightShift" => ">>",
        "op_UnsignedRightShift" => ">>>",
        "op_UnaryNegation" => "-",
        "op_UnaryPlus" => "+",
        "op_LogicalNot" => "!",
        "op_OnesComplement" => "~",
        "op_Increment" => "++",
        "op_Decrement" => "--",
        "op_True" => "true",
        "op_False" => "false",
        "op_Comma" => ",",
        "op_Range" => "..",
        "op_Equality" => "==",
        "op_Inequality" => "!=",
        "op_GreaterThan" => ">",
        "op_LessThan" => "<",
        "op_GreaterThanOrEqual" => ">=",
        "op_LessThanOrEqual" => "<=",
        _ => name[3..],
    };

    private static string Parameters(ParameterInfo[] parameters) =>
        string.Join(", ", parameters.Select(Parameter));

    private static string Parameter(ParameterInfo parameter)
    {
        Type type = parameter.ParameterType;
        string modifier = "";
        if (type.IsByRef)
        {
            modifier = parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref ";
            type = type.GetElementType()!;
        }
        else if (parameter.IsDefined(typeof(ParamArrayAttribute), false))
        {
            modifier = "params ";
        }
        else if (parameter.Position == 0 && parameter.Member is MethodInfo extension
                 && HasAttribute(extension, "System.Runtime.CompilerServices.ExtensionAttribute"))
        {
            modifier = "this ";
        }

        string value = parameter.HasDefaultValue ? " = " + Literal(parameter.RawDefaultValue, type) : "";
        string scoped = IsScoped(parameter) ? "scoped " : "";
        return $"{scoped}{modifier}{Annotated(type, Nulls.Create(parameter))} {parameter.Name ?? $"_{parameter.Position}"}{value}";
    }

    /// <summary>The caller-facing half of <c>scoped</c> parameters, from the attribute the compiler leaves behind.</summary>
    private static bool IsScoped(ParameterInfo parameter) =>
        parameter.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == "System.Runtime.CompilerServices.ScopedRefAttribute");

    /// <summary>Constraints in C# reading order: base class, interfaces, then the keyword constraints.</summary>
    private static string Constraints(Type[] genericParameters)
    {
        if (genericParameters.Length == 0)
        {
            return "";
        }

        List<string> clauses = [];
        foreach (Type parameter in genericParameters)
        {
            if (!parameter.IsGenericParameter)
            {
                continue;
            }

            GenericParameterAttributes attributes = parameter.GenericParameterAttributes;
            List<string> parts = [];
            bool isDelegate = false;
            foreach (Type constraint in parameter.GetGenericParameterConstraints())
            {
                if (constraint == typeof(ValueType) || constraint == typeof(object))
                {
                    continue;
                }

                if (constraint == typeof(MulticastDelegate))
                {
                    isDelegate = true;
                    continue;
                }

                parts.Add(Ref(constraint));
            }

            if (isDelegate)
            {
                parts.Add("delegate");
            }

            bool unmanaged = HasAttribute(parameter, "System.Runtime.CompilerServices.IsUnmanagedAttribute");
            if (unmanaged)
            {
                parts.Insert(0, "unmanaged");
            }
            else if ((attributes & GenericParameterAttributes.ReferenceTypeConstraint) != 0)
            {
                parts.Insert(0, "class");
            }
            else if ((attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0)
            {
                parts.Insert(0, "struct");
            }

            // notnull has no GenericParameterAttributes flag to read; it is deliberately not invented here.
            if ((attributes & GenericParameterAttributes.AllowByRefLike) != 0)
            {
                parts.Add("allows ref struct");
            }

            if ((attributes & GenericParameterAttributes.DefaultConstructorConstraint) != 0
                && (attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) == 0)
            {
                parts.Add("new()");
            }

            if (parts.Count > 0)
            {
                clauses.Add($"{parameter.Name} : {string.Join(", ", parts)}");
            }
        }

        return clauses.Count == 0 ? "" : " where " + string.Join(", ", clauses);
    }

    private static string Annotated(Type type, NullabilityInfo? nullability)
    {
        if (type.IsByRef)
        {
            return Annotated(type.GetElementType()!, nullability);
        }
        if (type.IsGenericParameter)
        {
            return type.Name;
        }
        string suffix = nullability?.ReadState == NullabilityState.Nullable && !type.IsValueType ? "?" : "";
        if (type.IsArray)
        {
            return Annotated(type.GetElementType()!, nullability?.ElementType)
                + "[" + new string(',', type.GetArrayRank() - 1) + "]" + suffix;
        }
        if (type.IsGenericType)
        {
            return Qualified(type.GetGenericTypeDefinition()) + "<" + string.Join(", ", type.GetGenericArguments()
                .Select((argument, index) => Annotated(argument, nullability?.GenericTypeArguments.ElementAtOrDefault(index)))) + ">" + suffix;
        }
        return Ref(type) + suffix;
    }

    private static string Ref(Type type)
    {
        if (type.IsGenericParameter)
        {
            return type.Name;
        }

        if (type == typeof(void))
        {
            return "void";
        }

        if (type.IsByRef)
        {
            return Ref(type.GetElementType()!);
        }

        if (type.IsPointer)
        {
            return Ref(type.GetElementType()!) + "*";
        }

        if (type.IsArray)
        {
            return Ref(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        }

        if (!type.IsGenericType)
        {
            return Qualified(type);
        }

        return $"{Qualified(type.GetGenericTypeDefinition())}<{string.Join(", ", type.GetGenericArguments().Select(Ref))}>";
    }

    /// <summary>A namespace-qualified name with nested types joined by '+', no metadata arity noise.</summary>
    private static string Qualified(Type type)
    {
        List<string> segments = [];
        for (Type? t = type; t is not null; t = t.DeclaringType)
        {
            string name = t.Name;
            int tick = name.IndexOf('`', StringComparison.Ordinal);
            segments.Add(tick >= 0 ? name[..tick] : name);
        }

        segments.Reverse();
        string ns = type.Namespace is { Length: > 0 } space ? space + "." : "";
        return ns + string.Join("+", segments);
    }

    /// <summary>How a metadata default reads at the declaration: an enum member, a round-trip literal, or <c>default</c>.</summary>
    private static string Literal(object? raw, Type declared)
    {
        if (raw is null)
        {
            return declared.IsValueType ? "default" : "null";
        }

        if (raw is DBNull)
        {
            return "<DBNull>";
        }

        if (raw.GetType().FullName == "System.Reflection.Missing")
        {
            return "<missing>";
        }

        Type plain = Nullable.GetUnderlyingType(declared) ?? declared;
        if (plain.IsEnum)
        {
            return EnumLiteral(plain, raw);
        }

        if (plain.IsByRefLike)
        {
            return "default";
        }

        switch (raw)
        {
            case string text:
                return Quote(text);
            case char ch:
                return QuoteChar(ch);
            case bool flag:
                return flag ? "true" : "false";
            case float single:
                return Floating(single, "float", "f");
            case double number:
                return Floating(number, "double", "");
            case decimal money:
                return money.ToString(CultureInfo.InvariantCulture) + "m";
            case IFormattable formattable when IsNumeric(plain):
                return formattable.ToString(null, CultureInfo.InvariantCulture);
        }

        if (plain.IsValueType && Equals(raw, Activator.CreateInstance(plain)))
        {
            return "default";
        }

        return $"<{Ref(plain)}:{raw}>";
    }

    private static string EnumLiteral(Type enumType, object raw)
    {
        Type underlying = Enum.GetUnderlyingType(enumType);
        object coerced = underlying == typeof(ulong)
            ? Convert.ChangeType(Convert.ToUInt64(raw, CultureInfo.InvariantCulture), underlying, CultureInfo.InvariantCulture)
            : Convert.ChangeType(Convert.ToInt64(raw, CultureInfo.InvariantCulture), underlying, CultureInfo.InvariantCulture);
        string? name = Enum.GetName(enumType, coerced);
        return name is not null
            ? $"{Ref(enumType)}.{name}"
            : $"({Ref(enumType)}){((IFormattable)coerced).ToString(null, CultureInfo.InvariantCulture)}";
    }

    private static string Constant(object raw)
    {
        if (raw is string text)
        {
            return Quote(text);
        }

        if (raw is char ch)
        {
            return QuoteChar(ch);
        }

        return Literal(raw, raw.GetType());
    }

    private static string Floating(double value, string keyword, string suffix)
    {
        if (!double.IsFinite(value))
        {
            return double.IsNaN(value) ? $"{keyword}.NaN" : $"{keyword}.{(value > 0 ? "Positive" : "Negative")}Infinity";
        }

        string text = keyword == "float" ? ((float)value).ToString("R", CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture);
        if (!text.Contains('.', StringComparison.Ordinal) && !text.Contains('E', StringComparison.OrdinalIgnoreCase))
        {
            text += ".0";
        }

        return text + suffix;
    }

    private static bool IsNumeric(Type type) => Type.GetTypeCode(type) switch
    {
        TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32
            or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => true,
        _ => false,
    };

    /// <summary>An approval file must be ASCII and byte-stable, so every non-printable char gets an escape.</summary>
    private static string Quote(string value)
    {
        StringBuilder sb = new(value.Length + 2);
        sb.Append('"');
        foreach (char ch in value)
        {
            sb.Append(ch switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\0' => "\\0",
                '\a' => "\\a",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\v' => "\\v",
                < ' ' or > '~' => $"\\u{(int)ch:X4}",
                _ => ch.ToString(),
            });
        }

        sb.Append('"');
        return sb.ToString();
    }

    private static string QuoteChar(char value) => Quote(value.ToString()).Replace('"', '\'');

    private static string Accessor(string accessorVis, string propertyVis, string word) =>
        accessorVis == propertyVis ? word : $"{accessorVis} {word}";

    /// <summary>The element type and length of a fixed-size buffer, or null for a normal field type.</summary>
    private static (Type Element, int Length)? FixedBufferOf(Type fieldType)
    {
        foreach (CustomAttributeData attribute in fieldType.GetCustomAttributesData())
        {
            if (attribute.AttributeType.FullName == "System.Runtime.CompilerServices.FixedBufferAttribute"
                && attribute.ConstructorArguments is [{ Value: Type element }, { Value: int length }])
            {
                return (element, length);
            }
        }

        return null;
    }

    private static bool IsRecordStruct(Type type)
    {
        if (!type.IsValueType)
        {
            return false;
        }

        MethodInfo? equality = type.GetMethod(
            "op_Equality", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, null, [type, type], null);
        return equality is not null && HasAttribute(equality, "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
    }

    private static bool IsDelegateType(Type type) => type.BaseType == typeof(MulticastDelegate);

    private static bool IsInit(MethodInfo setter) =>
        setter.ReturnParameter.GetRequiredCustomModifiers()
            .Any(modifier => modifier.FullName == "System.Runtime.CompilerServices.IsExternalInit");

    private static bool HasAttribute(MemberInfo member, string fullName) =>
        member.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == fullName);

    private static string? Visibility(MethodBase? member) => member switch
    {
        null => null,
        { IsPublic: true } => "public",
        { IsFamily: true } => "protected",
        { IsFamilyOrAssembly: true } => "protected internal",
        _ => null,
    };

    private static string? Visibility(FieldInfo field) =>
        field.IsPublic ? "public" : field.IsFamily ? "protected" : field.IsFamilyOrAssembly ? "protected internal" : null;

    private static string Line(string[] lines, int index) => index < lines.Length ? lines[index] : "<end of file>";

    private static string BaselinePath()
    {
        // Next to the test assembly, copied from the repository by the csproj.
        string beside = Path.Combine(AppContext.BaseDirectory, BaselineName);
        if (Environment.GetEnvironmentVariable("CUI_API_SURFACE") != "update")
        {
            return beside;
        }

        // When updating, write the repository copy rather than the build output.
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CuiSharp.slnx")))
            {
                return Path.Combine(dir.FullName, "docs", BaselineName);
            }
        }

        return beside;
    }
}
