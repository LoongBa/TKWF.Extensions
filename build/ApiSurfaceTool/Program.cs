using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var mode = args.FirstOrDefault(a => a is "--check" or "--update") ?? "--check";
var repoIdx = Array.IndexOf(args, "--repo");
if (repoIdx < 0 || repoIdx + 1 >= args.Length)
{
    Console.Error.WriteLine("usage: ApiSurfaceTool --repo <root> [--check|--update]");
    return 2;
}
var repo = Path.GetFullPath(args[repoIdx + 1]);
var framework = Path.Combine(repo, "_Framework");
var baselineDir = Path.Combine(repo, "build", "api-baseline");

if (!Directory.Exists(framework))
{
    Console.Error.WriteLine($"missing _Framework: {framework}");
    return 2;
}

var projects = Directory.GetDirectories(framework)
    .Where(d => d.EndsWith(".Abstractions", StringComparison.OrdinalIgnoreCase))
    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
    .Select(d => (Dir: d, Name: Path.GetFileName(d)))
    .ToList();

if (projects.Count == 0)
{
    Console.Error.WriteLine("no *.Abstractions projects found");
    return 2;
}

var current = new SortedDictionary<string, string>(StringComparer.Ordinal);
foreach (var (dir, name) in projects)
{
    var csproj = Path.Combine(dir, $"TKWF.{name.Replace(".Abstractions", "")}.csproj");
    var anyCsproj = Directory.GetFiles(dir, "*.csproj").FirstOrDefault();
    var projFile = File.Exists(csproj) ? csproj : anyCsproj;
    if (projFile is null)
    {
        Console.Error.WriteLine($"missing csproj: {dir}");
        return 2;
    }
    string packageId;
    try
    {
        var doc = XDocument.Load(projFile);
        packageId = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "PackageId")?.Value?.Trim() ?? "";
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"csproj parse failed {projFile}: {ex.Message}");
        return 2;
    }
    if (string.IsNullOrWhiteSpace(packageId))
    {
        Console.Error.WriteLine($"missing PackageId: {projFile}");
        return 2;
    }
    if (current.ContainsKey(packageId))
    {
        Console.Error.WriteLine($"duplicate PackageId: {packageId}");
        return 2;
    }
    try
    {
        var text = BuildSurface(packageId, dir);
        if (!text.Split('\n').Any(l => l.Length > 0 && !l.StartsWith('#')))
        {
            Console.Error.WriteLine($"empty public surface: {packageId} ({dir})");
            return 2;
        }
        current[packageId] = text;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"surface extraction failed {packageId}: {ex.Message}");
        return 2;
    }
}

if (mode == "--update")
{
    Directory.CreateDirectory(baselineDir);
    foreach (var old in Directory.GetFiles(baselineDir, "*.publicapi.txt"))
    {
        var pkg = Path.GetFileName(old)[..^".publicapi.txt".Length];
        if (!current.ContainsKey(pkg))
        {
            File.Delete(old);
            Console.WriteLine($"removed orphan baseline: {Path.GetFileName(old)}");
        }
    }
    foreach (var (pkg, text) in current)
    {
        var path = Path.Combine(baselineDir, $"{pkg}.publicapi.txt");
        File.WriteAllText(path, text.ReplaceLineEndings("\n"), new UTF8Encoding(false));
        Console.WriteLine($"updated {Path.GetFileName(path)} lines={text.Split('\n').Length}");
    }
    Console.WriteLine($"OK api-surface updated packages={current.Count}");
    return 0;
}

// check
var failures = new List<string>();
if (!Directory.Exists(baselineDir))
{
    failures.Add($"baseline dir missing: {baselineDir}");
}
else
{
    foreach (var file in Directory.GetFiles(baselineDir, "*.publicapi.txt"))
    {
        var pkg = Path.GetFileName(file)[..^".publicapi.txt".Length];
        if (!current.ContainsKey(pkg))
        {
            failures.Add($"orphan baseline: {Path.GetFileName(file)}");
        }
    }
}
foreach (var (pkg, text) in current)
{
    var path = Path.Combine(baselineDir, $"{pkg}.publicapi.txt");
    if (!File.Exists(path))
    {
        failures.Add($"missing baseline: {Path.GetFileName(path)}");
        continue;
    }
    var expected = File.ReadAllText(path, Encoding.UTF8).ReplaceLineEndings("\n");
    var actual = text.ReplaceLineEndings("\n");
    if (expected != actual)
    {
        var el = expected.Split('\n');
        var al = actual.Split('\n');
        var detail = new List<string> { $"drift {pkg} (baseline {el.Length} lines / current {al.Length} lines)" };
        var max = Math.Max(el.Length, al.Length);
        for (var i = 0; i < max && detail.Count < 12; i++)
        {
            var e = i < el.Length ? el[i] : "<EOF>";
            var a = i < al.Length ? al[i] : "<EOF>";
            if (e == a) continue;
            detail.Add($"  - {e}");
            detail.Add($"  + {a}");
        }
        failures.Add(string.Join('\n', detail));
    }
}
if (failures.Count > 0)
{
    foreach (var f in failures) Console.Error.WriteLine(f);
    Console.Error.WriteLine($"FAIL api-surface drift failures={failures.Count}");
    return 1;
}
Console.WriteLine($"OK api-surface packages={current.Count}");
return 0;

static string BuildSurface(string packageId, string projectDir)
{
    var typeMap = new Dictionary<string, TypeAcc>(StringComparer.Ordinal);
    var files = Directory.GetFiles(projectDir, "*.cs", SearchOption.AllDirectories)
        .Where(f => !IsIgnored(f, projectDir))
        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
        .ToList();
    if (files.Count == 0) throw new InvalidOperationException("no .cs files");
    foreach (var file in files)
    {
        var text = File.ReadAllText(file);
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*#\s*(?:if|elif|else|endif)\b", System.Text.RegularExpressions.RegexOptions.Multiline))
            throw new InvalidOperationException($"conditional compilation directive not supported in Abstractions source: {Path.GetRelativePath(projectDir, file)}");
        var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest), file);
        foreach (var d in tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
            throw new InvalidOperationException($"parse error {Path.GetFileName(file)}: {d.GetMessage()}");
        var root = tree.GetRoot();
        Walk(root, null, "", typeMap);
    }

    var sb = new StringBuilder();
    sb.Append($"# public-api-surface v1 package={packageId}\n");
    foreach (var (full, acc) in typeMap.OrderBy(k => k.Key, StringComparer.Ordinal))
    {
        sb.Append(acc.Header).Append('\n');
        foreach (var m in acc.Members.OrderBy(x => x, StringComparer.Ordinal))
            sb.Append("  ").Append(m).Append('\n');
    }
    return sb.ToString();

    static bool IsIgnored(string file, string projectDir)
    {
        var rel = Path.GetRelativePath(projectDir, file).Replace('\\', '/');
        return rel.StartsWith("bin/") || rel.StartsWith("obj/") || rel.Contains("/bin/") || rel.Contains("/obj/");
    }

    static void Walk(SyntaxNode node, string? parentFull, string ns, Dictionary<string, TypeAcc> map)
    {
        foreach (var child in node.ChildNodes())
        {
            switch (child)
            {
                case BaseNamespaceDeclarationSyntax nsd:
                {
                    var name = nsd.Name.ToString().Trim();
                    var fullNs = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
                    Walk(nsd, parentFull, fullNs, map);
                    break;
                }
                case TypeDeclarationSyntax td:
                {
                    if (!IsTypePublic(td, parentFull is not null)) break;
                    ProcessType(td, parentFull, ns, map);
                    break;
                }
                case EnumDeclarationSyntax ed:
                {
                    if (!HasPublic(ed.Modifiers)) break;
                    var name = ed.Identifier.Text;
                    var full = parentFull is null ? Prefix(ns, name) : parentFull + "+" + name;
                    var header = TypeAttrs(ed.AttributeLists)
                        + $"enum public {full}"
                        + (ed.BaseList is { Types.Count: > 0 } bl ? " : " + JoinTypes(bl) : "");
                    var acc = GetAcc(map, full, header);
                    for (var ei = 0; ei < ed.Members.Count; ei++)
                    {
                        var member = ed.Members[ei];
                        acc.Members.Add(Attrs(member.AttributeLists) + $"enum-member #{ei} " + member.Identifier.Text + (member.EqualsValue is { } ev ? " = " + Tokens(ev.Value) : ""));
                    }
                    break;
                }
                case DelegateDeclarationSyntax dd:
                {
                    if (!HasPublic(dd.Modifiers)) break;
                    var name = dd.Identifier.Text;
                    var full = parentFull is null ? Prefix(ns, name) : parentFull + "+" + name;
                    var mods = PublicMods(dd.Modifiers);
                    var header = TypeAttrs(dd.AttributeLists)
                        + $"delegate {mods}{full}{TypeParams(dd.TypeParameterList)} : {Tokens(dd.ReturnType)}"
                        + (dd.ParameterList is null ? "" : " (" + Params(dd.ParameterList.Parameters) + ")")
                        + (dd.ConstraintClauses.Count > 0 ? " " + string.Join(" ", dd.ConstraintClauses.Select(Tokens)) : "");
                    GetAcc(map, full, header);
                    break;
                }
            }
        }
    }

    static void ProcessType(TypeDeclarationSyntax td, string? parentFull, string ns, Dictionary<string, TypeAcc> map)
    {
        var name = td.Identifier.Text;
        var full = parentFull is null ? Prefix(ns, name) : parentFull + "+" + name;
        var kind = Kind(td);
        var mods = PublicMods(td.Modifiers);
        var header = new StringBuilder();
        header.Append(TypeAttrs(td.AttributeLists));
        header.Append($"type {kind} {mods}{full}{TypeParams(td.TypeParameterList)}");
        if (td is RecordDeclarationSyntax rds && rds.ParameterList is { Parameters.Count: > 0 } rpl)
            header.Append(" (").Append(Params(rpl.Parameters)).Append(')');
        if (td.BaseList is { Types.Count: > 0 } bl)
            header.Append(" : ").Append(string.Join(" ", bl.Types.Select(Tokens)));
        if (td.ConstraintClauses.Count > 0)
            header.Append(' ').Append(string.Join(" ", td.ConstraintClauses.Select(Tokens)));
        var acc = GetAcc(map, full, header.ToString());
        var isInterface = td is InterfaceDeclarationSyntax;

        foreach (var member in td.Members)
        {
            switch (member)
            {
                case BaseTypeDeclarationSyntax nested:
                    // nested types are emitted by recursion; record a marker on parent
                    if (nested is TypeDeclarationSyntax ntd && IsTypePublic(ntd, true))
                        acc.Members.Add("nested " + Kind(ntd) + " " + nested.Identifier.Text);
                    else if (nested is EnumDeclarationSyntax ned && IsNestedTypeVisible(ned.Modifiers))
                        acc.Members.Add("nested enum " + ned.Identifier.Text);
                    break;
                case FieldDeclarationSyntax fd:
                {
                    if (!IsMemberPublic(fd.Modifiers, isInterface)) break;
                    var mods2 = PublicMods(fd.Modifiers);
                    var attrs = MemberAttrs(fd.AttributeLists);
                    var isConst = fd.Modifiers.Any(SyntaxKind.ConstKeyword);
                    foreach (var v in fd.Declaration.Variables)
                    {
                        var init = isConst && v.Initializer is { } vi ? " = " + Tokens(vi.Value) : "";
                        acc.Members.Add($"{attrs}field {mods2}{Tokens(fd.Declaration.Type)} {v.Identifier.Text}{init}");
                    }
                    break;
                }
                case EventFieldDeclarationSyntax efd:
                {
                    if (!IsMemberPublic(efd.Modifiers, isInterface)) break;
                    var attrs = MemberAttrs(efd.AttributeLists);
                    foreach (var v in efd.Declaration.Variables)
                        acc.Members.Add($"{attrs}event {Tokens(efd.Declaration.Type)} {v.Identifier.Text}");
                    break;
                }
                case EventDeclarationSyntax ed2:
                {
                    if (!IsMemberPublic(ed2.Modifiers, isInterface)) break;
                    acc.Members.Add($"{MemberAttrs(ed2.AttributeLists)}event {PublicMods(ed2.Modifiers)}{Tokens(ed2.Type)} {ed2.Identifier.Text}");
                    break;
                }
                case PropertyDeclarationSyntax pd:
                {
                    if (!IsMemberPublic(pd.Modifiers, isInterface, pd.ExplicitInterfaceSpecifier)) break;
                    var accessors = pd.AccessorList is { } al
                        ? " { " + string.Join(" ", al.Accessors.Select(a => AccessorText(a)).Where(x => x.Length > 0)) + " }"
                        : " { get; }";
                    acc.Members.Add($"{MemberAttrs(pd.AttributeLists)}property {PublicMods(pd.Modifiers)}{Tokens(pd.Type)} {pd.Identifier.Text}{accessors}");
                    break;
                }
                case IndexerDeclarationSyntax id:
                {
                    if (!IsMemberPublic(id.Modifiers, isInterface, id.ExplicitInterfaceSpecifier)) break;
                    var accessors = id.AccessorList is { } al
                        ? " { " + string.Join(" ", al.Accessors.Select(a => AccessorText(a)).Where(x => x.Length > 0)) + " }"
                        : " { get; }";
                    acc.Members.Add($"{MemberAttrs(id.AttributeLists)}indexer {PublicMods(id.Modifiers)}{Tokens(id.Type)} this[{Params(id.ParameterList.Parameters)}]{accessors}");
                    break;
                }
                case MethodDeclarationSyntax md:
                {
                    if (!IsMemberPublic(md.Modifiers, isInterface, md.ExplicitInterfaceSpecifier)) break;
                    acc.Members.Add($"{MemberAttrs(md.AttributeLists)}method {PublicMods(md.Modifiers)}{Tokens(md.ReturnType)} {md.Identifier.Text}{TypeParams(md.TypeParameterList)}({Params(md.ParameterList.Parameters)})"
                        + (md.ConstraintClauses.Count > 0 ? " " + string.Join(" ", md.ConstraintClauses.Select(Tokens)) : ""));
                    break;
                }
                case ConstructorDeclarationSyntax cd:
                {
                    if (!IsMemberPublic(cd.Modifiers, isInterface: false)) break;
                    acc.Members.Add($"{MemberAttrs(cd.AttributeLists)}ctor {PublicMods(cd.Modifiers)}{name}({Params(cd.ParameterList.Parameters)})");
                    break;
                }
                case OperatorDeclarationSyntax od:
                {
                    if (!IsMemberPublic(od.Modifiers, isInterface: false)) break;
                    acc.Members.Add($"{MemberAttrs(od.AttributeLists)}operator {PublicMods(od.Modifiers)}{Tokens(od.ReturnType)} operator {od.OperatorToken.Text}({Params(od.ParameterList.Parameters)})");
                    break;
                }
                case ConversionOperatorDeclarationSyntax cod:
                {
                    if (!IsMemberPublic(cod.Modifiers, isInterface: false)) break;
                    acc.Members.Add($"{MemberAttrs(cod.AttributeLists)}operator {PublicMods(cod.Modifiers)}{Tokens(cod.Type)} operator {cod.ImplicitOrExplicitKeyword.Text} ({Params(cod.ParameterList.Parameters)})");
                    break;
                }
                case DestructorDeclarationSyntax:
                    break;
            }
        }
        foreach (var child in td.Members)
        {
            if (child is TypeDeclarationSyntax ntd2 && IsTypePublic(ntd2, true))
                ProcessType(ntd2, full, ns, map);
            else if (child is EnumDeclarationSyntax ned2 && IsNestedTypeVisible(ned2.Modifiers))
            {
                var nfull = full + "+" + ned2.Identifier.Text;
                var nh = TypeAttrs(ned2.AttributeLists) + $"enum {PublicMods(ned2.Modifiers)}{nfull}"
                    + (ned2.BaseList is { Types.Count: > 0 } nbl ? " : " + JoinTypes(nbl) : "");
                var na = GetAcc(map, nfull, nh);
                for (var ei = 0; ei < ned2.Members.Count; ei++)
                {
                    var em = ned2.Members[ei];
                    na.Members.Add(Attrs(em.AttributeLists) + $"enum-member #{ei} " + em.Identifier.Text + (em.EqualsValue is { } ev ? " = " + Tokens(ev.Value) : ""));
                }
            }
        }
    }

    static bool IsTypePublic(TypeDeclarationSyntax td, bool nested)
        => HasPublic(td.Modifiers) || (nested && IsProtectedVisible(td.Modifiers));

    static bool IsNestedTypeVisible(SyntaxTokenList mods)
        => HasPublic(mods) || IsProtectedVisible(mods);

    static bool IsProtectedVisible(SyntaxTokenList mods)
        => mods.Any(SyntaxKind.ProtectedKeyword) && !mods.Any(SyntaxKind.PrivateKeyword);

    static bool IsMemberPublic(SyntaxTokenList mods, bool isInterface, ExplicitInterfaceSpecifierSyntax? explicitSpec = null)
    {
        if (explicitSpec is not null) return false;
        if (mods.Any(SyntaxKind.PublicKeyword)) return true;
        if (isInterface && !mods.Any(SyntaxKind.PrivateKeyword) && !mods.Any(SyntaxKind.InternalKeyword) && !mods.Any(SyntaxKind.ProtectedKeyword))
            return true;
        return IsProtectedVisible(mods);
    }
    static bool HasPublic(SyntaxTokenList mods) => mods.Any(SyntaxKind.PublicKeyword);

    static string PublicMods(SyntaxTokenList mods)
    {
        var keep = new[] { "public", "protected", "internal", "abstract", "sealed", "static", "readonly", "virtual", "override", "extern", "unsafe", "ref", "const", "new", "default", "required", "volatile" };
        var sb = new StringBuilder();
        foreach (var m in mods)
        {
            var t = m.Text;
            if (t == "private") continue;
            if (keep.Contains(t)) sb.Append(t).Append(' ');
        }
        return sb.ToString();
    }

    static string Kind(TypeDeclarationSyntax td)
    {
        if (td is RecordDeclarationSyntax rd)
        {
            var k = rd.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "record struct" : rd.ClassOrStructKeyword.IsKind(SyntaxKind.ClassKeyword) ? "record class" : "record";
            return k;
        }
        return td.Keyword.Text;
    }
    static string Prefix(string ns, string name) => string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    static TypeAcc GetAcc(Dictionary<string, TypeAcc> map, string full, string header)
    {
        if (!map.TryGetValue(full, out var acc))
        {
            acc = new TypeAcc(header);
            map[full] = acc;
        }
        return acc;
    }

    static string Tokens(SyntaxNode node)
        => string.Join(" ", node.DescendantTokens(descendIntoTrivia: false).Where(t => !t.IsKind(SyntaxKind.EndOfFileToken) && !t.IsKind(SyntaxKind.None)).Select(t => t.Text));

    static string TypeAttrs(SyntaxList<AttributeListSyntax> lists) => Attrs(lists);
    static string MemberAttrs(SyntaxList<AttributeListSyntax> lists) => Attrs(lists);
    static string Attrs(SyntaxList<AttributeListSyntax> lists)
    {
        var attrs = new List<string>();
        foreach (var list in lists)
        {
            var target = list.Target is null ? "" : Tokens(list.Target) + ":";
            foreach (var a in list.Attributes)
                attrs.Add("[" + target + Tokens(a) + "]");
        }
        attrs.Sort(StringComparer.Ordinal);
        return attrs.Count == 0 ? "" : string.Join(" ", attrs) + " ";
    }
    static string TypeParams(TypeParameterListSyntax? tpl)
        => tpl is null || tpl.Parameters.Count == 0 ? "" : "<" + string.Join(", ", tpl.Parameters.Select(p => Tokens(p))) + ">";
    static string Params(SeparatedSyntaxList<ParameterSyntax> pl)
        => string.Join(", ", pl.Select(p =>
        {
            var attrs = Attrs(p.AttributeLists);
            var mods = string.Join(" ", p.Modifiers.Select(m => m.Text));
            var type = Tokens(p.Type!);
            var def = p.Default is { } d ? " = " + Tokens(d.Value) : "";
            return (attrs + (mods.Length > 0 ? mods + " " : "") + type + " " + p.Identifier.Text + def).Trim();
        }));
    static string AccessorText(AccessorDeclarationSyntax a)
    {
        var mods = a.Modifiers.Count == 0 ? "" : string.Join(" ", a.Modifiers.Select(m => m.Text)) + " ";
        var kw = a.Keyword.Text;
        return mods + kw + ";";
    }
    static string JoinTypes(BaseListSyntax bl) => string.Join(" ", bl.Types.Select(Tokens));
}

sealed class TypeAcc(string header)
{
    public string Header { get; } = header;
    public List<string> Members { get; } = new();
}





