using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Emas.Development
{
    /// <summary>Checks owned Runtime dependencies using Unity's actual compiler inputs and resolved C# symbols.</summary>
    internal static class Program
    {
        private sealed class Rules
        {
            /// <summary>Gets or sets the explicit Runtime module ownership and access rules.</summary>
            /// <value>Each source file belongs to the most specific declared owner.</value>
            public Module[] Modules { get; set; } = Array.Empty<Module>();

            /// <summary>Gets or sets copied spatial descriptors whose storage must stay free of live object handles.</summary>
            /// <value>Metadata names checked through copied storage and exposed property and method results.</value>
            public string[] ValueContracts { get; set; } = Array.Empty<string>();
        }

        private sealed class Module
        {
            /// <summary>Gets or sets the stable module identifier.</summary>
            /// <value>The name used by permitted dependency edges.</value>
            public string Name
            {
                get; set;
            }

            /// <summary>Gets or sets this module's repository-relative source roots.</summary>
            /// <value>Explicit ownership roots; nesting grants no dependency permission.</value>
            public string[] Roots { get; set; } = Array.Empty<string>();

            /// <summary>Gets or sets individual source files assigned to this owner.</summary>
            /// <value>Explicit mappings for existing files outside a cohesive feature root.</value>
            public string[] Files { get; set; } = Array.Empty<string>();

            /// <summary>Gets or sets the modules this owner may reference.</summary>
            /// <value>The permitted directed project dependency edges.</value>
            public string[] Allows { get; set; } = Array.Empty<string>();

            /// <summary>Gets or sets type names designated as cross-module contracts.</summary>
            /// <value>Metadata names validated against actual resolved source ownership.</value>
            public string[] Exports { get; set; } = Array.Empty<string>();

            /// <summary>Gets or sets explicitly offered internal members.</summary>
            /// <value>Roslyn documentation IDs for internal API exceptions.</value>
            public string[] InternalMembers { get; set; } = Array.Empty<string>();
        }

        private sealed class Inspection
        {
            private readonly string _repository;
            private readonly Rules _rules;
            private readonly HashSet<string> _errors = new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<string, HashSet<string>> _edges =
                new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            private readonly Dictionary<IAssemblySymbol, string> _references =
                new Dictionary<IAssemblySymbol, string>(SymbolEqualityComparer.Default);
            private readonly HashSet<IAssemblySymbol> _platformAssemblies =
                new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
            private readonly Dictionary<string, bool> _unityInstallations =
                new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            private IAssemblySymbol _runtimeAssembly;

            /// <summary>Creates an inspection with explicit source owners.</summary>
            /// <param name="repository">The resolved repository root.</param>
            /// <param name="rules">The declared ownership and access rules.</param>
            internal Inspection(string repository, Rules rules)
            {
                _repository = repository;
                _rules = rules;
                foreach (Module module in rules.Modules)
                {
                    _edges.Add(module.Name, new HashSet<string>(StringComparer.Ordinal));
                }
            }

            /// <summary>Checks one Unity compilation and prints any forbidden resolved dependency.</summary>
            /// <param name="compilation">The compilation reconstructed from Unity's response file.</param>
            /// <returns>True when source ownership, exports, access and dependency cycles are valid.</returns>
            internal bool Check(CSharpCompilation compilation)
            {
                CaptureReferences(compilation);
                ValidateExports(compilation);
                ValidateValueContracts(compilation);
                foreach (SyntaxTree tree in compilation.SyntaxTrees)
                {
                    Module consumer = Owner(tree.FilePath);
                    if (consumer == null)
                    {
                        Error(tree.GetRoot().GetLocation(), "Unowned compilation source: " + Relative(tree.FilePath));
                        continue;
                    }

                    SemanticModel semantic = compilation.GetSemanticModel(tree);
                    foreach (SyntaxNode node in tree.GetRoot().DescendantNodesAndSelf())
                    {
                        // Resolve uses and declarations, including var, generic arguments and inherited contracts.
                        if (node is ExpressionSyntax || node is TypeSyntax || node is AttributeSyntax
                            || node is ConstructorInitializerSyntax)
                        {
                            CheckAccessors(consumer, semantic.GetOperation(node), node.GetLocation());
                            SymbolInfo information = semantic.GetSymbolInfo(node);
                            CheckSymbol(consumer, information.Symbol, node.GetLocation());
                            foreach (ISymbol candidate in information.CandidateSymbols)
                            {
                                CheckSymbol(consumer, candidate, node.GetLocation());
                            }

                            if (node is ExpressionSyntax || node is TypeSyntax)
                            {
                                CheckType(
                                    consumer,
                                    semantic.GetTypeInfo(node).Type,
                                    node.GetLocation(),
                                    new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
                            }
                        }

                        if (node is MemberDeclarationSyntax || node is VariableDeclaratorSyntax
                            || node is ParameterSyntax || node is TypeParameterSyntax)
                        {
                            CheckSymbol(consumer, semantic.GetDeclaredSymbol(node), node.GetLocation());
                        }
                    }
                }

                CheckCycles();
                foreach (string error in _errors.OrderBy(value => value, StringComparer.Ordinal).Take(50))
                {
                    Console.Error.WriteLine(error);
                }
                if (_errors.Count > 50)
                {
                    Console.Error.WriteLine("Additional violations omitted from console: " + (_errors.Count - 50) + ".");
                }
                Console.WriteLine("Architecture: " + compilation.SyntaxTrees.Count()
                    + " source files, " + _rules.Modules.Length + " owners, " + _errors.Count
                    + " violations.");
                return _errors.Count == 0;
            }

            private Module Owner(string path)
            {
                string relative = Relative(path);
                Module owner = null;
                int specificity = -1;
                foreach (Module candidate in _rules.Modules)
                {
                    int score = candidate.Files.Any(file => string.Equals(
                            Normalize(file), relative, StringComparison.OrdinalIgnoreCase))
                        ? int.MaxValue : candidate.Roots.Where(root => relative.StartsWith(
                                Normalize(root).TrimEnd('/') + "/",
                                StringComparison.OrdinalIgnoreCase))
                            .Select(root => root.Length).DefaultIfEmpty(-1).Max();
                    if (score > specificity)
                    {
                        owner = candidate;
                        specificity = score;
                    }
                    else if (score >= 0 && score == specificity && owner != candidate)
                    {
                        _errors.Add("Ambiguous source ownership: " + relative);
                    }
                }
                return owner;
            }

            private Module Owner(INamedTypeSymbol type)
            {
                Module owner = null;
                foreach (Location location in type.OriginalDefinition.Locations.Where(location => location.IsInSource))
                {
                    Module candidate = Owner(location.SourceTree.FilePath);
                    if (owner != null && candidate != owner)
                    {
                        Error(location, "Partial type crosses module owners: " + type.ToDisplayString());
                    }
                    owner = candidate;
                }
                return owner;
            }

            private void ValidateExports(CSharpCompilation compilation)
            {
                foreach (Module module in _rules.Modules)
                {
                    foreach (string name in module.Exports)
                    {
                        INamedTypeSymbol type = compilation.GetTypeByMetadataName(name);
                        if (type == null || Owner(type) != module)
                        {
                            _errors.Add("Export '" + name + "' does not resolve to owner '" + module.Name + "'.");
                        }
                    }
                    foreach (string allowed in module.Allows)
                    {
                        if (!_edges.ContainsKey(allowed))
                        {
                            _errors.Add("Unknown allowed owner '" + allowed + "' in " + module.Name + ".");
                        }
                    }
                    foreach (string id in module.InternalMembers)
                    {
                        ISymbol symbol = DocumentationCommentId.GetFirstSymbolForDeclarationId(id, compilation);
                        if (symbol?.ContainingType == null || Owner(symbol.ContainingType) != module)
                        {
                            _errors.Add("Internal contract '" + id + "' does not resolve to owner '" + module.Name + "'.");
                        }
                    }
                }
            }

            private void ValidateValueContracts(CSharpCompilation compilation)
            {
                foreach (string name in _rules.ValueContracts)
                {
                    INamedTypeSymbol type = compilation.GetTypeByMetadataName(name);
                    if (type == null)
                    {
                        _errors.Add("Value contract does not resolve: " + name);
                        continue;
                    }
                    CheckValueStorage(type, type.Locations.FirstOrDefault(location => location.IsInSource),
                        name, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
                    foreach (ISymbol member in type.GetMembers().Where(
                        member => member.DeclaredAccessibility != Accessibility.Private))
                    {
                        if (member is IPropertySymbol referenceProperty
                                && (referenceProperty.ReturnsByRef || referenceProperty.ReturnsByRefReadonly)
                            || member is IMethodSymbol referenceMethod
                                && (referenceMethod.ReturnsByRef || referenceMethod.ReturnsByRefReadonly))
                        {
                            Error(
                                member.Locations.FirstOrDefault(),
                                "Live handle returned by copied value contract " + name + "."
                                + member.Name + ".");
                        }
                        ITypeSymbol result = member is IPropertySymbol property ? property.Type
                            : member is IFieldSymbol field ? field.Type
                            : member is IMethodSymbol method && (method.MethodKind == MethodKind.Ordinary
                                || method.MethodKind == MethodKind.UserDefinedOperator
                                || method.MethodKind == MethodKind.Conversion)
                                ? method.ReturnType : null;
                        if (result != null && result.SpecialType != SpecialType.System_Void)
                        {
                            CheckValueStorage(result, member.Locations.FirstOrDefault(), name + "." + member.Name,
                                new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
                        }
                    }
                }
            }

            private void CheckValueStorage(ITypeSymbol type, Location location, string path, HashSet<ITypeSymbol> seen)
            {
                if (type == null || !seen.Add(type))
                {
                    return;
                }
                if (type.SpecialType == SpecialType.System_String)
                {
                    return;
                }
                if (!(type is INamedTypeSymbol named) || !named.IsValueType || named.IsRefLikeType)
                {
                    Error(location, "Live handle in copied value contract " + path + ": " + type.ToDisplayString() + ".");
                    return;
                }

                foreach (IFieldSymbol field in named.GetMembers().OfType<IFieldSymbol>().Where(field => !field.IsStatic))
                {
                    CheckValueStorage(field.Type, location, path + "." + field.Name, seen);
                }
            }

            private void CheckSymbol(Module consumer, ISymbol symbol, Location location)
            {
                if (symbol == null)
                {
                    return;
                }
                if (symbol is IAliasSymbol alias)
                {
                    CheckSymbol(consumer, alias.Target, location);
                    return;
                }

                HashSet<ITypeSymbol> seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                CheckType(consumer, symbol as ITypeSymbol ?? symbol.ContainingType, location, seen);
                if (symbol is IMethodSymbol method)
                {
                    CheckType(consumer, method.ReturnType, location, seen);
                    foreach (IParameterSymbol parameter in method.Parameters)
                    {
                        CheckType(consumer, parameter.Type, location, seen);
                    }
                    foreach (ITypeSymbol argument in method.TypeArguments)
                    {
                        CheckType(consumer, argument, location, seen);
                    }
                    foreach (ITypeParameterSymbol parameter in method.OriginalDefinition.TypeParameters)
                    {
                        CheckType(consumer, parameter, location, seen);
                    }
                }
                else if (symbol is IPropertySymbol property)
                {
                    CheckType(consumer, property.Type, location, seen);
                }
                else if (symbol is IFieldSymbol field)
                {
                    CheckType(consumer, field.Type, location, seen);
                }
                else if (symbol is IEventSymbol @event)
                {
                    CheckType(consumer, @event.Type, location, seen);
                }
                else if (symbol is IParameterSymbol parameter)
                {
                    CheckType(consumer, parameter.Type, location, seen);
                }
                else if (symbol is ITypeParameterSymbol parameterType)
                {
                    foreach (ITypeSymbol constraint in parameterType.ConstraintTypes)
                    {
                        CheckType(consumer, constraint, location, seen);
                    }
                }

                INamedTypeSymbol declaringType = symbol.ContainingType;
                Module provider = declaringType == null ? null : Owner(declaringType);
                if (provider != null && provider != consumer && !(symbol is ITypeSymbol)
                    && symbol.DeclaredAccessibility != Accessibility.Public
                    && symbol.DeclaredAccessibility != Accessibility.Protected
                    && !provider.InternalMembers.Contains(symbol.GetDocumentationCommentId(), StringComparer.Ordinal)
                    && !(symbol is IMethodSymbol accessor && accessor.AssociatedSymbol != null
                        && provider.InternalMembers.Contains(
                            accessor.AssociatedSymbol.GetDocumentationCommentId(),
                            StringComparer.Ordinal)))
                {
                    Error(
                        location,
                        consumer.Name + " accesses implementation member "
                        + symbol.ToDisplayString() + " in " + provider.Name + ".");
                }
            }

            private void CheckAccessors(Module consumer, IOperation operation, Location location)
            {
                if (operation is IPropertyReferenceOperation property)
                {
                    IOperation target = operation;
                    while (target.Parent is ITupleOperation || target.Parent is IParenthesizedOperation)
                    {
                        target = target.Parent;
                    }
                    bool write = target.Parent is IAssignmentOperation assignment && assignment.Target == target
                        || target.Parent is IIncrementOrDecrementOperation;
                    bool read = !write || operation.Parent is ICompoundAssignmentOperation
                        || operation.Parent is ICoalesceAssignmentOperation
                        || operation.Parent is IIncrementOrDecrementOperation;
                    if (read)
                    {
                        CheckSymbol(consumer, property.Property.GetMethod, location);
                    }
                    if (write)
                    {
                        CheckSymbol(consumer, property.Property.SetMethod, location);
                    }
                }
                else if (operation is IEventReferenceOperation eventReference
                    && operation.Parent is IEventAssignmentOperation eventAssignment)
                {
                    CheckSymbol(
                        consumer,
                        eventAssignment.Adds
                            ? eventReference.Event.AddMethod
                            : eventReference.Event.RemoveMethod,
                        location);
                }
            }

            private void CheckType(Module consumer, ITypeSymbol type, Location location, HashSet<ITypeSymbol> seen)
            {
                if (type == null || !seen.Add(type))
                {
                    return;
                }
                if (type is IArrayTypeSymbol array)
                {
                    CheckType(consumer, array.ElementType, location, seen);
                    return;
                }
                if (type is IPointerTypeSymbol pointer)
                {
                    CheckType(consumer, pointer.PointedAtType, location, seen);
                    return;
                }
                if (type is ITypeParameterSymbol typeParameter)
                {
                    foreach (ITypeSymbol constraint in typeParameter.ConstraintTypes)
                    {
                        CheckType(consumer, constraint, location, seen);
                    }
                    return;
                }
                if (!(type is INamedTypeSymbol named))
                {
                    return;
                }

                IAssemblySymbol assembly = named.ContainingAssembly;
                if (assembly != null && !SymbolEqualityComparer.Default.Equals(assembly, _runtimeAssembly)
                    && (assembly.Identity.Name == "Emas.Editor"
                        || assembly.Identity.Name.StartsWith("UnityEditor", StringComparison.Ordinal)))
                {
                    Error(location, "Runtime references Editor assembly through " + named.ToDisplayString() + ".");
                }
                else if (assembly != null && !SymbolEqualityComparer.Default.Equals(assembly, _runtimeAssembly)
                    && !_platformAssemblies.Contains(assembly))
                {
                    string reference;
                    _references.TryGetValue(assembly, out reference);
                    Error(location, "Runtime references an undeclared application or tooling assembly " + assembly.Identity.Name
                        + " through " + named.ToDisplayString() + " (reference: " + (reference ?? "unresolved") + ").");
                }

                Module provider = Owner(named);
                if (provider != null && provider != consumer)
                {
                    _edges[consumer.Name].Add(provider.Name);
                    if (!consumer.Allows.Contains(provider.Name, StringComparer.Ordinal))
                    {
                        Error(
                            location,
                            "Forbidden edge " + consumer.Name + " -> " + provider.Name
                            + " through " + named.ToDisplayString() + ".");
                    }
                    else if (!provider.Exports.Contains(MetadataName(named.OriginalDefinition), StringComparer.Ordinal))
                    {
                        Error(
                            location,
                            consumer.Name + " accesses implementation type "
                            + named.ToDisplayString() + " in " + provider.Name + ".");
                    }
                }

                // Generic signatures and inheritance can leak a forbidden type through an otherwise allowed API.
                foreach (ITypeSymbol argument in named.TypeArguments)
                {
                    CheckType(consumer, argument, location, seen);
                }
                foreach (ITypeParameterSymbol parameter in named.OriginalDefinition.TypeParameters)
                {
                    CheckType(consumer, parameter, location, seen);
                }
                if (named.DelegateInvokeMethod != null)
                {
                    CheckType(consumer, named.DelegateInvokeMethod.ReturnType, location, seen);
                    foreach (IParameterSymbol parameter in named.DelegateInvokeMethod.Parameters)
                    {
                        CheckType(consumer, parameter.Type, location, seen);
                    }
                }
                CheckType(consumer, named.ContainingType, location, seen);
                CheckType(consumer, named.BaseType, location, seen);
                foreach (INamedTypeSymbol contract in named.Interfaces)
                {
                    CheckType(consumer, contract, location, seen);
                }
            }

            private void CaptureReferences(CSharpCompilation compilation)
            {
                _runtimeAssembly = compilation.Assembly;
                List<string> frameworkRoots = new List<string> { RuntimeEnvironment.GetRuntimeDirectory() };
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(windows))
                {
                    foreach (string framework in new[] { "Framework", "Framework64" })
                    {
                        string root = Path.Combine(windows, "Microsoft.NET", framework);
                        if (Directory.Exists(root))
                        {
                            frameworkRoots.AddRange(Directory.EnumerateDirectories(root)
                                .Where(profile => File.Exists(Path.Combine(profile, "mscorlib.dll"))));
                        }
                    }
                }

                foreach (PortableExecutableReference reference in compilation.References.OfType<PortableExecutableReference>())
                {
                    IAssemblySymbol assembly = compilation.GetAssemblyOrModuleSymbol(reference) as IAssemblySymbol;
                    if (assembly == null || string.IsNullOrEmpty(reference.FilePath))
                    {
                        continue;
                    }
                    string path = Path.GetFullPath(reference.FilePath);
                    _references[assembly] = path;
                    if (!IsBelow(path, _repository) && (frameworkRoots.Any(root => IsBelow(path, root))
                        || IsUnityPlatformReference(path, assembly.Identity.Name)))
                    {
                        _platformAssemblies.Add(assembly);
                    }
                }
            }

            private bool IsUnityPlatformReference(string path, string assembly)
            {
                for (DirectoryInfo directory = new DirectoryInfo(Path.GetDirectoryName(path));
                    directory?.Parent != null;
                    directory = directory.Parent)
                {
                    if (!string.Equals(directory.Name, "Data", StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(directory.Parent.Name, "Editor", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string data = directory.FullName;
                    string engine = Path.Combine(data, "Managed", "UnityEngine");
                    bool installed;
                    if (!_unityInstallations.TryGetValue(data, out installed))
                    {
                        string executable = Path.Combine(directory.Parent.FullName, "Unity.exe");
                        FileVersionInfo version = File.Exists(executable) ? FileVersionInfo.GetVersionInfo(executable) : null;
                        installed = version?.CompanyName == "Unity Technologies"
                            && version.ProductName == "Unity"
                            && version.FileDescription == "Unity Editor"
                            && File.Exists(Path.Combine(engine, "UnityEngine.CoreModule.dll"));
                        _unityInstallations.Add(data, installed);
                    }
                    if (!installed)
                    {
                        return false;
                    }
                    if (IsBelow(path, engine))
                    {
                        return (assembly == "UnityEngine" || assembly.StartsWith("UnityEngine.", StringComparison.Ordinal))
                            && !assembly.Contains("TestRunner");
                    }
                    string managed = Path.GetDirectoryName(path);
                    if (IsBelow(path, Path.Combine(data, "PlaybackEngines"))
                        && string.Equals(Path.GetFileName(managed), "Managed", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(Path.Combine(managed, "UnityEngine.CoreModule.dll")))
                    {
                        return (assembly == "UnityEngine" || assembly.StartsWith("UnityEngine.", StringComparison.Ordinal))
                            && !assembly.Contains("TestRunner");
                    }
                    if (IsBelow(path, Path.Combine(data, "NetStandard")))
                    {
                        return true;
                    }
                    string mono = Path.Combine(data, "MonoBleedingEdge", "lib", "mono");
                    if (IsBelow(path, mono))
                    {
                        string profile = Path.GetRelativePath(mono, path).Split(Path.DirectorySeparatorChar)[0];
                        return File.Exists(Path.Combine(mono, profile, "mscorlib.dll"));
                    }
                    return false;
                }
                return false;
            }

            private static bool IsBelow(string path, string directory)
            {
                string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }

            private void CheckCycles()
            {
                InspectCycles(_edges, "Module cycle: ");
                Dictionary<string, HashSet<string>> declared = _rules.Modules.ToDictionary(
                    module => module.Name,
                    module => new HashSet<string>(
                        module.Allows.Where(owner => _edges.ContainsKey(owner)), StringComparer.Ordinal),
                    StringComparer.Ordinal);
                InspectCycles(declared, "Declared module cycle: ");
            }

            private void InspectCycles(Dictionary<string, HashSet<string>> graph, string message)
            {
                HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
                HashSet<string> active = new HashSet<string>(StringComparer.Ordinal);
                foreach (string owner in graph.Keys)
                {
                    Visit(graph, owner, visited, active, new List<string>(), message);
                }
            }

            private void Visit(Dictionary<string, HashSet<string>> graph, string owner, HashSet<string> visited,
                HashSet<string> active, List<string> path, string message)
            {
                if (active.Contains(owner))
                {
                    _errors.Add(message + string.Join(" -> ", path.Concat(new[] { owner })));
                    return;
                }
                if (!visited.Add(owner))
                {
                    return;
                }

                active.Add(owner);
                path.Add(owner);
                foreach (string dependency in graph[owner])
                {
                    Visit(graph, dependency, visited, active, path, message);
                }
                path.RemoveAt(path.Count - 1);
                active.Remove(owner);
            }

            private string Relative(string path)
            {
                return Normalize(Path.GetRelativePath(_repository, Path.GetFullPath(path)));
            }

            private void Error(Location location, string message)
            {
                FileLinePositionSpan span = location == null ? default(FileLinePositionSpan) : location.GetLineSpan();
                _errors.Add(
                    (location == null ? "rules"
                        : Relative(span.Path) + ":" + (span.StartLinePosition.Line + 1))
                    + ": " + message);
            }
        }

        private static int Main(string[] args)
        {
            if (args.Length < 3 || args.Length > 4 || args.Length == 4 && args[3] != "--require-player")
            {
                Console.Error.WriteLine("Usage: Architecture <repository-root> <Unity-project> <rules.json> [--require-player]");
                return 2;
            }

            try
            {
                string repository = Path.GetFullPath(args[0]);
                string project = Path.GetFullPath(args[1]);
                Rules rules = JsonSerializer.Deserialize<Rules>(
                    File.ReadAllText(args[2]),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (rules == null || rules.Modules.Length == 0)
                {
                    throw new InvalidOperationException("At least one explicit source owner is required.");
                }
                return CompilerInputs.Check(
                    repository,
                    project,
                    args.Length == 4,
                    compilation => new Inspection(repository, rules).Check(compilation)) ? 0 : 1;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }
        }

        private static string Normalize(string path)
        {
            return path.Replace('\\', '/');
        }

        private static string MetadataName(INamedTypeSymbol type)
        {
            string name = type.MetadataName;
            INamedTypeSymbol parent = type.ContainingType;
            while (parent != null)
            {
                name = parent.MetadataName + "+" + name;
                parent = parent.ContainingType;
            }
            string scope = type.ContainingNamespace.ToDisplayString();
            return scope.Length == 0 ? name : scope + "." + name;
        }
    }
}
