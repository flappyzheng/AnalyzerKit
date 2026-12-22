using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AnalyzerKit
{
    /// <summary>
    /// 生命周期引用约束（通用版）：
    /// AK0001：静态字段/属性禁止持有“受生命周期管理的对象”（场景/会话/实体等，可配置）；
    /// AK0002：指定“宿主类型”（如 Entity 组件，可配置）的实例字段/属性禁止缓存场景/会话等上下文对象。
    ///
    /// 引用包装类型（默认 EntityRef / EntityReference / SessionRef，可配置）内部包住受管对象是允许的。
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class LifecycleReferenceAnalyzer : DiagnosticAnalyzer
    {
        const string Category = "AnalyzerKit.Lifecycle";

        public static readonly DiagnosticDescriptor StaticLifecycleReferenceRule = new(
            id: "AK0001",
            title: "禁止静态引用生命周期对象",
            messageFormat: "静态成员 {0}.{1} 持有 {2}；请改为宿主组件的实例状态，或使用引用包装类型（如 EntityRef<T>）",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor OwnerCachesLifecycleReferenceRule = new(
            id: "AK0002",
            title: "组件禁止缓存场景/会话等上下文对象",
            messageFormat: "类型 {0} 的成员 {1} 缓存了 {2}；请改用引用包装类型（如 EntityRef<T>/SessionRef）或通过宿主获取",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(StaticLifecycleReferenceRule, OwnerCachesLifecycleReferenceRule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();

            context.RegisterCompilationStartAction(start =>
            {
                var optionsProvider = start.Options.AnalyzerConfigOptionsProvider;
                var settingsByTree = new ConcurrentDictionary<SyntaxTree, AnalyzerSettings>();
                var fileConfigCache = new ConcurrentDictionary<string, FileConfig>();

                start.RegisterSymbolAction(ctx =>
                {
                    var tree = ctx.Symbol.Locations.FirstOrDefault()?.SourceTree;

                    if (tree == null) return;

                    var settings = settingsByTree.GetOrAdd(tree,
                        t => AnalyzerSettings.Load(optionsProvider, t, fileConfigCache));

                    if (settings.IsPathExcluded(tree.FilePath))
                    {
                        return;
                    }

                    AnalyzeMember(ctx, settings);
                }, SymbolKind.Field, SymbolKind.Property);
            });
        }

        static void AnalyzeMember(SymbolAnalysisContext context, AnalyzerSettings settings)
        {
            var symbol = context.Symbol;

            if (symbol.IsImplicitlyDeclared)
            {
                return;
            }

            var containingType = symbol.ContainingType;

            if (containingType == null) return;
            if (containingType.TypeKind == TypeKind.Enum) return;

            var location = symbol.Locations.FirstOrDefault() ?? Location.None;
            var memberType = symbol is IFieldSymbol field ? field.Type : ((IPropertySymbol)symbol).Type;

            if (symbol.IsStatic)
            {
                var tracked = FindTrackedType(memberType, settings.TrackedTypes, settings.WrapperTypeNames);

                if (tracked != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StaticLifecycleReferenceRule,
                        location,
                        containingType.ToDisplayString(),
                        symbol.Name,
                        tracked));
                }

                return;
            }

            if (settings.ForbiddenOwnerMemberTypes.Count == 0)
            {
                return;
            }

            if (!DerivesFromAny(containingType, settings.OwnerTypes))
            {
                return;
            }

            var forbidden = FindTrackedType(memberType, settings.ForbiddenOwnerMemberTypes, settings.WrapperTypeNames);

            if (forbidden != null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    OwnerCachesLifecycleReferenceRule,
                    location,
                    containingType.ToDisplayString(),
                    symbol.Name,
                    forbidden));
            }
        }

        static bool DerivesFromAny(INamedTypeSymbol type, ImmutableHashSet<string> baseTypeNames)
        {
            if (baseTypeNames.Count == 0) return false;

            for (var current = type; current != null; current = current.BaseType)
            {
                if (baseTypeNames.Contains(GetFullName(current)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 取不含可空注解的完整类型名（如 Fantasy.Scene），避免 `Scene?` 与配置项不匹配。
        /// 嵌套类型用点连接（Outer.Inner）。
        /// </summary>
        static string GetFullName(INamedTypeSymbol type)
        {
            var names = new List<string>();
            var ns = type.ContainingNamespace;
            var prefix = ns is { IsGlobalNamespace: false } ? ns.ToDisplayString() : string.Empty;

            for (var current = type; current != null; current = current.ContainingType)
            {
                names.Add(current.Name);
            }

            names.Reverse();
            var typeName = string.Join(".", names);

            return prefix.Length == 0 ? typeName : prefix + "." + typeName;
        }

        /// <summary>类型本身、基类链或数组/泛型元素是否命中受管类型；引用包装类型内部跳过。</summary>
        static string? FindTrackedType(ITypeSymbol type, ImmutableHashSet<string> trackedTypeNames,
            ImmutableHashSet<string> wrapperTypeNames)
        {
            if (trackedTypeNames.Count == 0)
            {
                return null;
            }

            if (type is IArrayTypeSymbol array)
            {
                return FindTrackedType(array.ElementType, trackedTypeNames, wrapperTypeNames);
            }

            if (type is not INamedTypeSymbol named)
            {
                return null;
            }

            if (IsWrapperType(named, wrapperTypeNames))
            {
                return null;
            }

            for (var current = named; current != null; current = current.BaseType)
            {
                var fullName = GetFullName(current);

                if (trackedTypeNames.Contains(fullName))
                {
                    return fullName;
                }
            }

            foreach (var argument in named.TypeArguments)
            {
                var found = FindTrackedType(argument, trackedTypeNames, wrapperTypeNames);

                if (found != null) return found;
            }

            return null;
        }

        static bool IsWrapperType(INamedTypeSymbol named, ImmutableHashSet<string> wrapperTypeNames)
        {
            if (wrapperTypeNames.Count == 0) return false;

            var definition = named.OriginalDefinition;

            if (wrapperTypeNames.Contains(definition.Name))
            {
                return true;
            }

            return wrapperTypeNames.Contains(GetFullName(definition));
        }
    }
}
