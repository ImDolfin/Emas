using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Emas.Development
{
    /// <summary>Selects actual Unity compiler profiles and records precisely which inputs were checked.</summary>
    internal static class CompilerInputs
    {
        private sealed class Candidate
        {
            /// <summary>Stores the response file path.</summary>
            internal string Path;

            /// <summary>Stores parsed compiler inputs.</summary>
            internal CSharpCommandLineArguments Arguments;

            /// <summary>Stores the logical compiler profile identifier.</summary>
            internal string Profile;

            /// <summary>Indicates an Editor compilation.</summary>
            internal bool Editor;

            /// <summary>Stores incomplete compiler input diagnostics.</summary>
            internal string Stale;

            /// <summary>Stores an incompatible historical Unity version, when present.</summary>
            internal string Unsupported;
        }

        /// <summary>Analyzes every available current profile, requiring Editor and optionally Player inputs.</summary>
        /// <param name="repository">The package root.</param>
        /// <param name="project">The compiled Unity project.</param>
        /// <param name="requirePlayer">Whether a current Player profile is required.</param>
        /// <param name="inspect">The resolved-symbol inspection applied to each compilation.</param>
        /// <returns>True when all current profiles pass and required profiles exist.</returns>
        internal static bool Check(string repository, string project, bool requirePlayer, Func<CSharpCompilation, bool> inspect)
        {
            string artifacts = System.IO.Path.Combine(project, "Library", "Bee", "artifacts");
            List<Candidate> candidates = new List<Candidate>();
            List<object> receipt = new List<object>();
            string versionFile = System.IO.Path.Combine(
                project, "ProjectSettings", "ProjectVersion.txt");
            Match version = File.Exists(versionFile)
                ? Regex.Match(
                    File.ReadAllText(versionFile),
                    @"m_EditorVersion: (\d+)\.(\d+)\.(\d+)")
                : Match.Empty;
            string expectedVersion = version.Success
                ? "UNITY_" + version.Groups[1].Value + "_" + version.Groups[2].Value + "_"
                    + version.Groups[3].Value
                : null;
            foreach (string response in Directory.Exists(artifacts)
                ? Directory.EnumerateFiles(artifacts, "Emas.Runtime.rsp", SearchOption.AllDirectories) : Array.Empty<string>())
            {
                CSharpCommandLineArguments arguments = CSharpCommandLineParser.Default.Parse(
                    CSharpCommandLineParser.SplitCommandLineIntoArguments(
                        File.ReadAllText(response), false), project, null);
                string[] defines = arguments.ParseOptions.PreprocessorSymbolNames.OrderBy(
                    value => value, StringComparer.Ordinal).ToArray();
                bool editor = defines.Contains("UNITY_EDITOR", StringComparer.Ordinal);
                string identity = string.Join(";", defines) + "|" + arguments.ParseOptions.LanguageVersion + "|"
                    + arguments.CompilationOptions.OutputKind + "|" + arguments.CompilationOptions.Platform + "|"
                    + arguments.CompilationOptions.AllowUnsafe + "|" + arguments.CompilationOptions.CheckOverflow + "|"
                    + arguments.CompilationOptions.NullableContextOptions + "|"
                    + arguments.CompilationOptions.OptimizationLevel + "|"
                    + string.Join(";", arguments.MetadataReferences.Select(reference =>
                        ReferenceIdentity(Resolve(project, reference.Reference)) + ":"
                        + string.Join(",", reference.Properties.Aliases) + ":"
                        + reference.Properties.EmbedInteropTypes).OrderBy(
                            value => value, StringComparer.Ordinal));
                HashSet<string> inputs = new HashSet<string>(arguments.SourceFiles.Select(
                    file => System.IO.Path.GetFullPath(file.Path)), StringComparer.OrdinalIgnoreCase);
                string[] missing = Directory.EnumerateFiles(
                    System.IO.Path.Combine(repository, "Runtime"),
                    "*.cs",
                    SearchOption.AllDirectories)
                    .Where(file => !System.IO.Path.GetRelativePath(
                            System.IO.Path.Combine(repository, "Runtime"), file)
                        .Split(System.IO.Path.DirectorySeparatorChar).Any(part => part.StartsWith(".", StringComparison.Ordinal)
                            || part.EndsWith("~", StringComparison.Ordinal)))
                    .Where(file => !inputs.Contains(System.IO.Path.GetFullPath(file))).ToArray();
                string[] absent = arguments.SourceFiles.Select(file => file.Path)
                    .Concat(arguments.MetadataReferences.Select(reference => Resolve(project, reference.Reference)))
                    .Where(file => !File.Exists(file)).ToArray();
                candidates.Add(new Candidate
                {
                    Path = response,
                    Arguments = arguments,
                    Profile = (editor ? "Editor-" : "Player-") + Hash(Encoding.UTF8.GetBytes(identity)).Substring(0, 12),
                    Editor = editor,
                    Unsupported = expectedVersion != null && defines.Any(define =>
                        Regex.IsMatch(define, @"^UNITY_\d+_\d+_\d+$") && define != expectedVersion)
                        ? "Historical Unity version differs from " + expectedVersion : null,
                    Stale = missing.Length > 0
                        ? "Unity compiler inputs are stale; missing " + missing.Length
                            + " sources (first: " + missing[0] + ")."
                        : absent.Length > 0
                            ? "Unity compiler inputs are stale; missing " + absent.Length
                                + " files (first: " + absent[0] + ")."
                            : null
                });
            }

            bool success = true;
            bool editorChecked = false;
            bool playerChecked = false;
            foreach (IGrouping<string, Candidate> profile in candidates.GroupBy(candidate => candidate.Profile))
            {
                Candidate selected = profile.Where(candidate => candidate.Stale == null)
                    .OrderByDescending(candidate => File.GetLastWriteTimeUtc(candidate.Path)).FirstOrDefault()
                    ?? profile.OrderByDescending(candidate => File.GetLastWriteTimeUtc(candidate.Path)).First();
                string outcome;
                if (selected.Unsupported != null)
                {
                    outcome = "not_checked_unsupported";
                    Console.WriteLine(selected.Profile + ": " + selected.Unsupported);
                }
                else if (selected.Stale != null)
                {
                    outcome = "not_checked_stale";
                    Console.WriteLine(selected.Profile + ": " + selected.Stale);
                    if (selected.Editor || requirePlayer)
                    {
                        success = false;
                    }
                }
                else
                {
                    Diagnostic[] argumentErrors = selected.Arguments.Errors.Where(
                        error => error.Severity == DiagnosticSeverity.Error).ToArray();
                    if (argumentErrors.Length > 0)
                    {
                        foreach (Diagnostic error in argumentErrors)
                        {
                            Console.Error.WriteLine(error);
                        }
                        outcome = "invalid_compiler_arguments";
                        success = false;
                    }
                    else
                    {
                        CSharpCompilation compilation = Compile(selected.Arguments, project);
                        Diagnostic[] errors = compilation.GetDiagnostics().Where(
                            error => error.Severity == DiagnosticSeverity.Error).ToArray();
                        if (errors.Length > 0)
                        {
                            foreach (Diagnostic error in errors.Take(20))
                            {
                                Console.Error.WriteLine(error);
                            }
                            Console.Error.WriteLine(
                                "Architecture analysis requires a resolved compilation; "
                                + errors.Length + " compiler errors prevent proof.");
                            outcome = "unresolved_compilation";
                            success = false;
                        }
                        else
                        {
                            Console.WriteLine("Compiler input: " + selected.Path);
                            bool passed = inspect(compilation);
                            outcome = passed ? "checked_pass" : "checked_fail";
                            success &= passed;
                            editorChecked |= selected.Editor;
                            playerChecked |= !selected.Editor;
                        }
                    }
                }
                receipt.Add(new
                {
                    profile = selected.Profile,
                    required = selected.Unsupported == null && (selected.Editor || requirePlayer),
                    outcome,
                    notCheckedReason = selected.Unsupported ?? selected.Stale,
                    response = selected.Path,
                    responseSha256 = Hash(File.ReadAllBytes(selected.Path)),
                    selection = "Newest source-complete candidate within this define, language and reference profile",
                    superseded = profile.Where(candidate => candidate != selected).Select(candidate => candidate.Path).ToArray(),
                    defines = selected.Arguments.ParseOptions.PreprocessorSymbolNames.ToArray(),
                    language = selected.Arguments.ParseOptions.LanguageVersion.ToString(),
                    sources = selected.Arguments.SourceFiles.Select(file => Fingerprint(file.Path)).ToArray(),
                    references = selected.Arguments.MetadataReferences.Select(
                        reference => Fingerprint(Resolve(project, reference.Reference))).ToArray()
                });
            }
            if (!editorChecked)
            {
                Console.Error.WriteLine("Required Editor profile not checked: missing, stale or invalid compiler inputs.");
                success = false;
            }
            if (!playerChecked)
            {
                Console.WriteLine("Player profile: not_checked_missing_or_stale"
                    + (requirePlayer ? " (required)."
                        : " (optional; run a real Player build for target coverage)."));
                success &= !requirePlayer;
            }
            string reports = System.IO.Path.Combine(repository, "TestResults", "Architecture~");
            Directory.CreateDirectory(reports);
            File.WriteAllText(System.IO.Path.Combine(reports, "profiles.json"), JsonSerializer.Serialize(new
            {
                editorChecked,
                playerChecked,
                requirePlayer,
                success,
                profiles = receipt,
                limits = "Only recorded compiler profiles are covered. Reflection, dynamic invocation, "
                    + "serialized links and unexecuted generators require separate review."
            }, new JsonSerializerOptions { WriteIndented = true }));
            return success;
        }

        private static CSharpCompilation Compile(CSharpCommandLineArguments arguments, string project)
        {
            SyntaxTree[] syntax = arguments.SourceFiles.Select(file => CSharpSyntaxTree.ParseText(
                File.ReadAllText(file.Path), arguments.ParseOptions, file.Path)).ToArray();
            MetadataReference[] references = arguments.MetadataReferences.Select(reference => MetadataReference.CreateFromFile(
                Resolve(project, reference.Reference), reference.Properties)).ToArray();
            return CSharpCompilation.Create("Emas.Runtime", syntax, references, arguments.CompilationOptions);
        }

        private static object Fingerprint(string path)
        {
            return new
            {
                path,
                sha256 = File.Exists(path) ? Hash(File.ReadAllBytes(path)) : null
            };
        }

        private static string ReferenceIdentity(string path)
        {
            return File.Exists(path) ? AssemblyName.GetAssemblyName(path).FullName : System.IO.Path.GetFileName(path);
        }

        private static string Resolve(string project, string path)
        {
            return System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(project, path);
        }

        private static string Hash(byte[] bytes)
        {
            using (SHA256 algorithm = SHA256.Create())
            {
                return BitConverter.ToString(algorithm.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
