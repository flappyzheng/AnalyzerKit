using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AnalyzerKit.Tests
{
    internal static class AnalyzerTestHost
    {
        /// <summary>模拟 Fantasy 框架所在的外部程序集（真实项目里是 NuGet/Unity 包程序集，不是用户程序集）。</summary>
        const string FrameworkStubs = """
            namespace Fantasy
            {
                public interface IEntity
                {
                    bool IsDisposed { get; }
                }

                public class Scene : IEntity
                {
                    public bool IsDisposed => false;
                }

                namespace Network
                {
                    public class Session : IEntity
                    {
                        public bool IsDisposed => false;
                    }
                }

                namespace Entitas
                {
                    public class Entity : IEntity
                    {
                        public bool IsDisposed => false;
                    }
                }

                public readonly struct EntityReference<T> where T : class, IEntity
                {
                }
            }
            namespace Hotfix.Common
            {
                public readonly struct EntityRef<T> where T : class, Fantasy.IEntity {}
                public readonly struct SessionRef {}
            }
            """;

        static readonly ImmutableArray<MetadataReference> References = LoadReferences();

        static readonly MetadataReference FrameworkReference = CompileFrameworkStubs();

        static ImmutableArray<MetadataReference> LoadReferences()
        {
            var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");

            if (string.IsNullOrEmpty(trusted))
            {
                return ImmutableArray.Create<MetadataReference>();
            }

            return trusted
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => MetadataReference.CreateFromFile(path))
                .ToImmutableArray<MetadataReference>();
        }

        static MetadataReference CompileFrameworkStubs()
        {
            var tree = CSharpSyntaxTree.ParseText(FrameworkStubs, path: "FrameworkStubs.cs");
            var compilation = CSharpCompilation.Create(
                "Fantasy.FrameworkStubs",
                new[] { tree },
                References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);

            if (!result.Success)
            {
                throw new InvalidOperationException("FRAMEWORK STUB COMPILE ERRORS: "
                    + string.Join(" | ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            }

            return MetadataReference.CreateFromImage(stream.ToArray());
        }

        public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
            string source,
            IReadOnlyDictionary<string, string>? editorConfig = null,
            IReadOnlyDictionary<string, string>? globalConfig = null,
            string? path = null,
            bool separateFrameworkAssembly = true)
        {
            var tree = CSharpSyntaxTree.ParseText(source, path: path ?? "Test.cs");
            var references = separateFrameworkAssembly ? References.Add(FrameworkReference) : References;
            var compilation = CSharpCompilation.Create(
                "AnalyzerKit.Tests.Sample",
                new[] { tree },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var provider = new TestAnalyzerConfigOptionsProvider(editorConfig, globalConfig);
            var options = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, provider);
            var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new LifecycleReferenceAnalyzer());
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();

            if (errors.Length > 0)
            {
                throw new InvalidOperationException("SAMPLE COMPILE ERRORS: " + string.Join(" | ", errors.Select(e => e.ToString())));
            }

            var withAnalyzers = compilation.WithAnalyzers(analyzers, options);

            return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        }

        sealed class TestAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
        {
            readonly AnalyzerConfigOptions _global;
            readonly AnalyzerConfigOptions _tree;

            public TestAnalyzerConfigOptionsProvider(
                IReadOnlyDictionary<string, string>? editorConfig,
                IReadOnlyDictionary<string, string>? globalConfig)
            {
                _tree = new TestOptions(editorConfig);
                _global = new TestOptions(globalConfig);
            }

            public override AnalyzerConfigOptions GlobalOptions => _global;

            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _tree;

            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _global;
        }

        sealed class TestOptions : AnalyzerConfigOptions
        {
            readonly IReadOnlyDictionary<string, string>? _values;

            public TestOptions(IReadOnlyDictionary<string, string>? values)
            {
                _values = values;
            }

            public override bool TryGetValue(string key, out string value)
            {
                if (_values != null && _values.TryGetValue(key, out var found))
                {
                    value = found;
                    return true;
                }

                value = string.Empty;
                return false;
            }
        }
    }
}
