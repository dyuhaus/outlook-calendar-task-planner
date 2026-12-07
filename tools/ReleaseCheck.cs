// Release check (build tooling, not shipped). Run: dotnet run tools/ReleaseCheck.cs -- <path to TaskPlanner.exe>
//   or: dotnet run tools/ReleaseCheck.cs -- --packages src/TaskPlanner.App/packages.lock.json
//   or: dotnet run tools/ReleaseCheck.cs -- --zip <exe> <zip> <ISO 8601 timestamp>   (download ZIP holding only the exe)
// Verifies the exe is a 64-bit .NET Framework 4.8 assembly that carries every dependency the installer must write,
// and lists its embedded resources and assembly references. Exit code 1 on any failure.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

if (args.Length == 4 && args[0] == "--zip")
{
    // Owner's standard: an exe is handed over only inside a ZIP. One entry, fixed timestamp (the commit time),
    // so the same exe always gives the same ZIP. Verifies the entry against the exe before returning.
    var exePath = args[1];
    var zipPath = args[2];
    var stamp = DateTimeOffset.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
    using (var zipStream = File.Create(zipPath))
    using (var archive = new System.IO.Compression.ZipArchive(zipStream, System.IO.Compression.ZipArchiveMode.Create))
    {
        var entry = archive.CreateEntry(Path.GetFileName(exePath), System.IO.Compression.CompressionLevel.SmallestSize);
        entry.LastWriteTime = stamp;
        using var entryStream = entry.Open();
        using var exeStream = File.OpenRead(exePath);
        exeStream.CopyTo(entryStream);
    }

    using var check = System.IO.Compression.ZipFile.OpenRead(zipPath);
    if (check.Entries.Count != 1) { Console.WriteLine("FAILED: ZIP must hold exactly one file"); return 1; }
    using var sha = System.Security.Cryptography.SHA256.Create();
    using var inZip = check.Entries[0].Open();
    var inZipHash = Convert.ToHexString(sha.ComputeHash(inZip)).ToLowerInvariant();
    var exeHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exePath))).ToLowerInvariant();
    if (inZipHash != exeHash) { Console.WriteLine("FAILED: exe inside the ZIP differs from the release exe"); return 1; }
    Console.WriteLine($"ZIP: {Path.GetFileName(zipPath)}, {new FileInfo(zipPath).Length:N0} bytes, holds {check.Entries[0].FullName} (SHA-256 {exeHash})");
    return 0;
}

if (args.Length == 2 && args[0] == "--packages")
{
    // Lists the packages that ship with the app (direct and transitive), from the NuGet lock file.
    using var lockDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(args[1]));
    var deps = lockDoc.RootElement.GetProperty("dependencies").GetProperty(".NETFramework,Version=v4.8");
    foreach (var p in deps.EnumerateObject().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
    {
        var type = p.Value.GetProperty("type").GetString();
        if ((type == "Direct" || type == "Transitive") && !p.Name.StartsWith("Microsoft.NETFramework.ReferenceAssemblies", StringComparison.Ordinal))
            Console.WriteLine($"  {p.Name} {p.Value.GetProperty("resolved").GetString()} ({type})");
    }
    return 0;
}

var path = args.Length > 0 ? args[0] : throw new ArgumentException("path to TaskPlanner.exe");
using var stream = File.OpenRead(path);
using var pe = new PEReader(stream);
var md = pe.GetMetadataReader();
var failures = new List<string>();

Console.WriteLine($"File: {Path.GetFileName(path)} ({new FileInfo(path).Length:N0} bytes)");
Console.WriteLine($"Machine: {pe.PEHeaders.CoffHeader.Machine}; subsystem: {pe.PEHeaders.PEHeader!.Subsystem}");
if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64) failures.Add("not x64");
if (pe.PEHeaders.PEHeader.Subsystem != Subsystem.WindowsGui) failures.Add("not a GUI exe");

var asm = md.GetAssemblyDefinition();
Console.WriteLine($"Assembly: {md.GetString(asm.Name)} {asm.Version}");
foreach (var h in md.CustomAttributes)
{
    var ca = md.GetCustomAttribute(h);
    if (ca.Constructor.Kind != HandleKind.MemberReference) continue;
    var parent = md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent;
    if (parent.Kind != HandleKind.TypeReference) continue;
    var name = md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name);
    if (name is "TargetFrameworkAttribute" or "AssemblyInformationalVersionAttribute")
    {
        var blob = md.GetBlobReader(ca.Value);
        blob.ReadUInt16();
        Console.WriteLine($"{name.Replace("Attribute", "")}: {blob.ReadSerializedString()}");
    }
}

Console.WriteLine("References:");
foreach (var h in md.AssemblyReferences)
{
    var r = md.GetAssemblyReference(h);
    Console.WriteLine($"  {md.GetString(r.Name)} {r.Version}");
}

var resources = md.ManifestResources.Select(h => md.GetString(md.GetManifestResource(h).Name)).OrderBy(n => n, StringComparer.Ordinal).ToList();
Console.WriteLine("Embedded resources:");
foreach (var r in resources) Console.WriteLine("  " + r);

string[] required =
{
    "deps/Microsoft.Identity.Client.dll", "deps/Microsoft.Identity.Client.Broker.dll", "deps/Microsoft.Identity.Client.NativeInterop.dll",
    "deps/msalruntime.dll", "deps/System.Text.Json.dll", "deps/TaskPlanner.Core.dll", "deps/TaskPlanner.Infrastructure.dll",
    "deps/TaskPlanner.exe.config", "TaskPlanner.themes.json", "TaskPlanner.g.resources",
};
foreach (var r in required)
    if (!resources.Contains(r)) failures.Add("missing resource " + r);
foreach (var r in resources.Where(r => r.StartsWith("deps/") && (r.Contains("arm64") || r.Contains("_x86") || r.EndsWith(".pdb"))))
    failures.Add("unexpected resource " + r);

// Install-path rule (CLAUDE.md "Layout"): Program, AppInfo and everything in TaskPlanner.App.Install run from the downloaded
// exe before the dependency DLLs exist, so their IL may reference only .NET Framework assemblies and each other
// (Program may also call AppMain, which only runs from the install folder).
var allowedAssemblies = new HashSet<string>(StringComparer.Ordinal)
{
    "mscorlib", "System", "System.Core", "System.Xaml", "WindowsBase", "PresentationCore", "PresentationFramework", "System.Drawing", "System.Windows.Forms", "System.Xml",
};
string TopLevelName(TypeDefinitionHandle h)
{
    var td = md.GetTypeDefinition(h);
    while (td.IsNested) td = md.GetTypeDefinition(td.GetDeclaringType());
    var ns = md.GetString(td.Namespace);
    return (ns.Length > 0 ? ns + "." : "") + md.GetString(td.Name);
}
bool IsInstallPath(string topLevel) =>
    topLevel.StartsWith("TaskPlanner.App.Install.", StringComparison.Ordinal) || topLevel == "TaskPlanner.App.AppInfo" || topLevel == "TaskPlanner.App.Program";
var installViolations = new SortedSet<string>(StringComparer.Ordinal);
var checkedMethods = 0;
var provider = new RefCollector(md);
foreach (var typeHandle in md.TypeDefinitions)
{
    var owner = TopLevelName(typeHandle);
    if (!IsInstallPath(owner)) continue;
    var type = md.GetTypeDefinition(typeHandle);
    void Note(IEnumerable<(string Assembly, string Type)> refs, string where)
    {
        foreach (var (assembly, typeName) in refs)
        {
            if (assembly == "" ) // same assembly
            {
                if (!IsInstallPath(typeName) && !(owner == "TaskPlanner.App.Program" && typeName == "TaskPlanner.App.AppMain") && !typeName.StartsWith("<", StringComparison.Ordinal))
                    installViolations.Add($"{where} -> {typeName} (app code outside the install path)");
            }
            else if (!allowedAssemblies.Contains(assembly))
            {
                installViolations.Add($"{where} -> [{assembly}] {typeName}");
            }
        }
    }

    if (!type.BaseType.IsNil) Note(provider.FromHandle(type.BaseType), owner + " base type");
    foreach (var ih in type.GetInterfaceImplementations()) Note(provider.FromHandle(md.GetInterfaceImplementation(ih).Interface), owner + " interface");
    foreach (var fh in type.GetFields()) Note(provider.FromField(fh), owner + "." + md.GetString(md.GetFieldDefinition(fh).Name));
    foreach (var mh in type.GetMethods())
    {
        var method = md.GetMethodDefinition(mh);
        var where = owner + "::" + md.GetString(method.Name);
        Note(provider.FromMethodSignature(method.Signature), where + " signature");
        if (method.RelativeVirtualAddress == 0) continue;
        checkedMethods++;
        var body = pe.GetMethodBody(method.RelativeVirtualAddress);
        if (!body.LocalSignature.IsNil) Note(provider.FromLocals(body.LocalSignature), where + " locals");
        foreach (var token in IlTokens.Read(body.GetILBytes() ?? Array.Empty<byte>()))
            Note(provider.FromToken(token), where);
    }
}

Console.WriteLine($"Install path: {checkedMethods} method bodies checked for references outside the .NET Framework");
foreach (var v in installViolations) Console.WriteLine("  VIOLATION " + v);
if (installViolations.Count > 0) failures.Add(installViolations.Count + " install-path reference(s) outside the .NET Framework");
if (checkedMethods < 20) failures.Add("install-path check found too few methods (" + checkedMethods + ")");

if (failures.Count > 0)
{
    Console.WriteLine("FAILED: " + string.Join("; ", failures));
    return 1;
}

Console.WriteLine("OK");
return 0;

/// <summary>Collects (assembly, type) pairs referenced by metadata handles; assembly "" means this assembly.</summary>
sealed class RefCollector : ISignatureTypeProvider<string, object?>
{
    private readonly MetadataReader _md;
    private List<(string, string)> _found = new();

    public RefCollector(MetadataReader md) => _md = md;

    public IEnumerable<(string Assembly, string Type)> FromHandle(EntityHandle h)
    {
        _found = new();
        Visit(h);
        return _found;
    }

    public IEnumerable<(string Assembly, string Type)> FromField(FieldDefinitionHandle h)
    {
        _found = new();
        _md.GetFieldDefinition(h).DecodeSignature(this, null);
        return _found;
    }

    public IEnumerable<(string Assembly, string Type)> FromMethodSignature(BlobHandle sig)
    {
        _found = new();
        var decoder = new SignatureDecoder<string, object?>(this, _md, null);
        var reader = _md.GetBlobReader(sig);
        decoder.DecodeMethodSignature(ref reader);
        return _found;
    }

    public IEnumerable<(string Assembly, string Type)> FromLocals(StandaloneSignatureHandle h)
    {
        _found = new();
        _md.GetStandaloneSignature(h).DecodeLocalSignature(this, null);
        return _found;
    }

    public IEnumerable<(string Assembly, string Type)> FromToken(int token)
    {
        _found = new();
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind is HandleKind.TypeReference or HandleKind.TypeDefinition or HandleKind.TypeSpecification or HandleKind.MemberReference
            or HandleKind.MethodDefinition or HandleKind.FieldDefinition or HandleKind.MethodSpecification)
            Visit(h);
        return _found;
    }

    private void Visit(EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.TypeReference:
                GetTypeFromReference(_md, (TypeReferenceHandle)h, 0);
                break;
            case HandleKind.TypeDefinition:
                GetTypeFromDefinition(_md, (TypeDefinitionHandle)h, 0);
                break;
            case HandleKind.TypeSpecification:
                _md.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(this, null);
                break;
            case HandleKind.MemberReference:
                var mr = _md.GetMemberReference((MemberReferenceHandle)h);
                Visit(mr.Parent);
                if (mr.GetKind() == MemberReferenceKind.Method) mr.DecodeMethodSignature(this, null);
                else mr.DecodeFieldSignature(this, null);
                break;
            case HandleKind.MethodDefinition:
                var md = _md.GetMethodDefinition((MethodDefinitionHandle)h);
                GetTypeFromDefinition(_md, md.GetDeclaringType(), 0);
                md.DecodeSignature(this, null);
                break;
            case HandleKind.FieldDefinition:
                var fd = _md.GetFieldDefinition((FieldDefinitionHandle)h);
                GetTypeFromDefinition(_md, fd.GetDeclaringType(), 0);
                fd.DecodeSignature(this, null);
                break;
            case HandleKind.MethodSpecification:
                var ms = _md.GetMethodSpecification((MethodSpecificationHandle)h);
                Visit(ms.Method);
                ms.DecodeSignature(this, null);
                break;
        }
    }

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var tr = reader.GetTypeReference(handle);
        var name = (tr.Namespace.IsNil ? "" : reader.GetString(tr.Namespace) + ".") + reader.GetString(tr.Name);
        var scope = tr.ResolutionScope;
        while (scope.Kind == HandleKind.TypeReference)
        {
            var outer = reader.GetTypeReference((TypeReferenceHandle)scope);
            name = reader.GetString(outer.Namespace) + "." + reader.GetString(outer.Name) + "+" + name;
            scope = outer.ResolutionScope;
        }

        if (scope.Kind == HandleKind.AssemblyReference)
            _found.Add((reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name), name));
        return name;
    }

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var td = reader.GetTypeDefinition(handle);
        while (td.IsNested) td = reader.GetTypeDefinition(td.GetDeclaringType());
        var name = (td.Namespace.IsNil ? "" : reader.GetString(td.Namespace) + ".") + reader.GetString(td.Name);
        _found.Add(("", name));
        return name;
    }

    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
    public string GetSZArrayType(string elementType) => elementType + "[]";
    public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[,]";
    public string GetByReferenceType(string elementType) => elementType + "&";
    public string GetPointerType(string elementType) => elementType + "*";
    public string GetPinnedType(string elementType) => elementType;
    public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments) => genericType;
    public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
    public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
    public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
}

/// <summary>Walks IL and returns every metadata token operand.</summary>
static class IlTokens
{
    public static IEnumerable<int> Read(byte[] il)
    {
        var i = 0;
        while (i < il.Length)
        {
            int op = il[i++];
            if (op == 0xFE) op = 0xFE00 | il[i++];
            var size = OperandSize(op, il, i);
            if (IsTokenOperand(op)) yield return BitConverter.ToInt32(il, i);
            i += size;
        }
    }

    private static bool IsTokenOperand(int op) => op switch
    {
        0x28 or 0x6F or 0x73 or 0x29 => op != 0x29, // call, callvirt, newobj (calli takes a signature)
        0x70 or 0x74 or 0x75 or 0x79 or 0x7B or 0x7C or 0x7D or 0x7E or 0x7F or 0x80 or 0x81 or 0x8C or 0x8D or 0x8F or 0xA3 or 0xA4 or 0xA5
            or 0xC2 or 0xC6 or 0xD0 or 0x71 or 0x27 => true,
        0xFE06 or 0xFE07 or 0xFE15 or 0xFE16 or 0xFE1C => true, // ldftn, ldvirtftn, initobj, constrained., sizeof
        _ => false,
    };

    private static int OperandSize(int op, byte[] il, int at)
    {
        if (op >= 0xFE00)
            return op switch { 0xFE09 or 0xFE0A or 0xFE0B or 0xFE0C or 0xFE0D or 0xFE0E => 2, 0xFE12 or 0xFE19 => 1, 0xFE06 or 0xFE07 or 0xFE15 or 0xFE16 or 0xFE1C => 4, _ => 0 };
        if (op == 0x45) return 4 + 4 * BitConverter.ToInt32(il, at); // switch
        if ((op >= 0x0E && op <= 0x13) || op == 0x1F || (op >= 0x2B && op <= 0x37) || op == 0xDE) return 1;
        if (op == 0x20 || op == 0x22 || (op >= 0x38 && op <= 0x44) || op == 0xDD) return 4;
        if (op == 0x21 || op == 0x23) return 8;
        if (op == 0x27 || op == 0x28 || op == 0x29 || op == 0x6F || op == 0x70 || op == 0x71 || op == 0x72 || op == 0x73 || op == 0x74 || op == 0x75 || op == 0x79
            || (op >= 0x7B && op <= 0x81) || op == 0x8C || op == 0x8D || op == 0x8F || (op >= 0xA3 && op <= 0xA5) || op == 0xC2 || op == 0xC6 || op == 0xD0) return 4;
        return 0;
    }
}
