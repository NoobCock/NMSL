// NMSL.Recon — Mono.Cecil assembly dumper for game recon.
// Usage:
//   NMSL.Recon <assembly.dll>                          dump all types (namespace, name, base type)
//   NMSL.Recon <assembly.dll> --detail <nameFilter>    dump fields/properties/methods of types whose
//                                                      full name contains <nameFilter> (case-insensitive)
//   NMSL.Recon <assembly.dll> --il <Type::Method>      dump IL of one method (first overload match)
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: NMSL.Recon <assembly.dll> [--detail <typeNameFilter>] [--il <Type::Method>]");
    return 1;
}

string assemblyPath = args[0];
if (!File.Exists(assemblyPath))
{
    Console.Error.WriteLine($"file not found: {assemblyPath}");
    return 1;
}

var resolver = new DefaultAssemblyResolver();
string? dir = Path.GetDirectoryName(Path.GetFullPath(assemblyPath));
if (dir is not null) resolver.AddSearchDirectory(dir);

using var module = ModuleDefinition.ReadModule(assemblyPath, new ReaderParameters
{
    AssemblyResolver = resolver,
    ReadingMode = ReadingMode.Deferred,
});

string? mode = args.Length >= 2 ? args[1] : null;
string? arg = args.Length >= 3 ? args[2] : null;

switch (mode)
{
    case null:
        DumpTypeList(module);
        return 0;

    case "--detail":
        if (arg is null) { Console.Error.WriteLine("--detail requires a type name filter"); return 1; }
        return DumpDetail(module, arg);

    case "--il":
        if (arg is null) { Console.Error.WriteLine("--il requires <Type::Method>"); return 1; }
        return DumpIl(module, arg);

    default:
        Console.Error.WriteLine($"unknown option: {mode}");
        return 1;
}

static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition module)
{
    foreach (var t in module.Types)
    {
        yield return t;
        foreach (var n in Nested(t)) yield return n;
    }

    static IEnumerable<TypeDefinition> Nested(TypeDefinition t)
    {
        foreach (var n in t.NestedTypes)
        {
            yield return n;
            foreach (var nn in Nested(n)) yield return nn;
        }
    }
}

static void DumpTypeList(ModuleDefinition module)
{
    Console.WriteLine($"# assembly: {module.Assembly.FullName}");
    Console.WriteLine($"# module:   {module.Name}, types: {AllTypes(module).Count()}");
    Console.WriteLine("# columns:  FullName | BaseType");
    foreach (var t in AllTypes(module).OrderBy(t => t.FullName, StringComparer.Ordinal))
        Console.WriteLine($"{t.FullName} | {t.BaseType?.FullName ?? "-"}");
}

static int DumpDetail(ModuleDefinition module, string filter)
{
    var matches = AllTypes(module)
        .Where(t => t.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase))
        .OrderBy(t => t.FullName, StringComparer.Ordinal)
        .ToList();
    if (matches.Count == 0)
    {
        Console.Error.WriteLine($"no types match '{filter}'");
        return 2;
    }
    foreach (var t in matches)
    {
        Console.WriteLine($"=== {t.FullName} : {t.BaseType?.FullName ?? "-"} ===");
        if (t.HasInterfaces)
            Console.WriteLine($"  implements: {string.Join(", ", t.Interfaces.Select(i => i.InterfaceType.FullName))}");
        foreach (var f in t.Fields)
            Console.WriteLine($"  field   {FieldVis(f)} {(f.IsStatic ? "static " : "")}{f.FieldType.FullName} {f.Name}");
        foreach (var p in t.Properties)
            Console.WriteLine($"  prop    {p.PropertyType.FullName} {p.Name} {{ {(p.GetMethod != null ? "get; " : "")}{(p.SetMethod != null ? "set; " : "")}}}");
        foreach (var m in t.Methods)
        {
            string ps = string.Join(", ", m.Parameters.Select(p => $"{p.ParameterType.FullName} {p.Name}"));
            Console.WriteLine($"  method  {MethodVis(m)} {(m.IsStatic ? "static " : "")}{m.ReturnType.FullName} {m.Name}({ps})");
        }
        Console.WriteLine();
    }
    return 0;

    static string FieldVis(FieldDefinition f) => f.IsPublic ? "public" : f.IsPrivate ? "private" : "protected/internal";
    static string MethodVis(MethodDefinition m) => m.IsPublic ? "public" : m.IsPrivate ? "private" : "protected/internal";
}

static int DumpIl(ModuleDefinition module, string spec)
{
    int sep = spec.IndexOf("::", StringComparison.Ordinal);
    if (sep < 0)
    {
        Console.Error.WriteLine("--il expects <TypeName>::<MethodName>");
        return 1;
    }
    string typeName = spec[..sep];
    string methodName = spec[(sep + 2)..];

    var type = AllTypes(module).FirstOrDefault(t =>
        t.FullName.Equals(typeName, StringComparison.OrdinalIgnoreCase) ||
        t.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase));
    if (type is null)
    {
        Console.Error.WriteLine($"type not found: {typeName}");
        return 2;
    }

    var methods = type.Methods.Where(m => m.Name.Equals(methodName, StringComparison.OrdinalIgnoreCase)).ToList();
    if (methods.Count == 0)
    {
        Console.Error.WriteLine($"method not found: {type.FullName}::{methodName}");
        return 2;
    }

    foreach (var method in methods)
    {
        string ps = string.Join(", ", method.Parameters.Select(p => $"{p.ParameterType.FullName} {p.Name}"));
        Console.WriteLine($"=== {method.ReturnType.FullName} {type.FullName}::{method.Name}({ps}) ===");
        if (!method.HasBody)
        {
            Console.WriteLine("  (no body)");
            continue;
        }
        foreach (var v in method.Body.Variables)
            Console.WriteLine($"  .local [{v.Index}] {v.VariableType.FullName}");
        foreach (var ins in method.Body.Instructions)
            Console.WriteLine($"  {ins}");
        Console.WriteLine();
    }
    return 0;
}
