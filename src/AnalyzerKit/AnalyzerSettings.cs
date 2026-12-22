using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AnalyzerKit
{
    /// <summary>
    /// 分析器配置。读取优先级：
    /// 1) .editorconfig 的 analyzer_kit_* 键（按语法树）；
    /// 2) 源码目录向上查找的 .analyzerkit 文件（key=value，适合 Unity 等不传 analyzerconfig 的构建系统）；
    /// 3) MSBuild 属性（csproj 设 AnalyzerKit* 并 CompilerVisibleProperty 暴露，走 build_property.*）；
    /// 4) 默认值（Fantasy-Next 约定）。
    /// 列表用 ; 或 , 分隔；配置为 none 表示禁用该类检查。
    /// </summary>
    internal sealed class AnalyzerSettings
    {
        public const string ConfigFileName = ".analyzerkit";

        public const string EditorTrackedTypes = "analyzer_kit_tracked_types";
        public const string EditorOwnerTypes = "analyzer_kit_owner_types";
        public const string EditorForbiddenOwnerMemberTypes = "analyzer_kit_forbidden_owner_member_types";
        public const string EditorWrapperTypeNames = "analyzer_kit_wrapper_type_names";
        public const string EditorExcludePathPrefixes = "analyzer_kit_exclude_path_prefixes";

        public const string FileTrackedTypes = "tracked_types";
        public const string FileOwnerTypes = "owner_types";
        public const string FileForbiddenOwnerMemberTypes = "forbidden_owner_member_types";
        public const string FileWrapperTypeNames = "wrapper_type_names";
        public const string FileExcludePathPrefixes = "exclude_path_prefixes";

        public const string MsBuildTrackedTypes = "AnalyzerKitTrackedTypes";
        public const string MsBuildOwnerTypes = "AnalyzerKitOwnerTypes";
        public const string MsBuildForbiddenOwnerMemberTypes = "AnalyzerKitForbiddenOwnerMemberTypes";
        public const string MsBuildWrapperTypeNames = "AnalyzerKitWrapperTypeNames";
        public const string MsBuildExcludePathPrefixes = "AnalyzerKitExcludePathPrefixes";

        static readonly string[] DefaultTrackedTypes =
        {
            "Fantasy.Scene",
            "Fantasy.Network.Session",
            "Fantasy.Entitas.Entity",
        };

        static readonly string[] DefaultOwnerTypes =
        {
            "Fantasy.Entitas.Entity",
        };

        static readonly string[] DefaultForbiddenOwnerMemberTypes =
        {
            "Fantasy.Scene",
            "Fantasy.Network.Session",
        };

        static readonly string[] DefaultWrapperTypeNames =
        {
            "EntityRef",
            "EntityReference",
            "SessionRef",
        };

        static readonly string[] EmptyValues = Array.Empty<string>();

        public ImmutableHashSet<string> TrackedTypes { get; }

        public ImmutableHashSet<string> OwnerTypes { get; }

        public ImmutableHashSet<string> ForbiddenOwnerMemberTypes { get; }

        /// <summary>引用包装类型简单名（如 EntityRef / SessionRef）；包装类型内部的类型参数不再被递归判定。</summary>
        public ImmutableHashSet<string> WrapperTypeNames { get; }

        /// <summary>路径前缀匹配的排除列表（如 Library/PackageCache/），命中的源码文件完全跳过分析。</summary>
        public ImmutableArray<string> ExcludePathPrefixes { get; }

        AnalyzerSettings(
            ImmutableHashSet<string> trackedTypes,
            ImmutableHashSet<string> ownerTypes,
            ImmutableHashSet<string> forbiddenOwnerMemberTypes,
            ImmutableHashSet<string> wrapperTypeNames,
            ImmutableArray<string> excludePathPrefixes)
        {
            TrackedTypes = trackedTypes;
            OwnerTypes = ownerTypes;
            ForbiddenOwnerMemberTypes = forbiddenOwnerMemberTypes;
            WrapperTypeNames = wrapperTypeNames;
            ExcludePathPrefixes = excludePathPrefixes;
        }

        public static AnalyzerSettings Load(
            AnalyzerConfigOptionsProvider provider,
            SyntaxTree? tree,
            ConcurrentDictionary<string, FileConfig>? fileConfigCache = null)
        {
            var treeOptions = tree != null ? provider.GetOptions(tree) : provider.GlobalOptions;
            var globalOptions = provider.GlobalOptions;
            var fileOptions = LoadFileConfig(tree?.FilePath, fileConfigCache);

            string? Get(string editorKey, string fileKey, string msbuildKey)
            {
                if (treeOptions.TryGetValue(editorKey, out var treeValue) && !string.IsNullOrWhiteSpace(treeValue))
                {
                    return treeValue;
                }

                if (fileOptions.TryGetValue(fileKey, out var fileValue) && !string.IsNullOrWhiteSpace(fileValue))
                {
                    return fileValue;
                }

                if (globalOptions.TryGetValue("build_property." + msbuildKey, out var globalValue)
                    && !string.IsNullOrWhiteSpace(globalValue))
                {
                    return globalValue;
                }

                if (globalOptions.TryGetValue(editorKey, out var editorGlobalValue)
                    && !string.IsNullOrWhiteSpace(editorGlobalValue))
                {
                    return editorGlobalValue;
                }

                return null;
            }

            return new AnalyzerSettings(
                Parse(Get(EditorTrackedTypes, FileTrackedTypes, MsBuildTrackedTypes), DefaultTrackedTypes),
                Parse(Get(EditorOwnerTypes, FileOwnerTypes, MsBuildOwnerTypes), DefaultOwnerTypes),
                Parse(Get(EditorForbiddenOwnerMemberTypes, FileForbiddenOwnerMemberTypes, MsBuildForbiddenOwnerMemberTypes), DefaultForbiddenOwnerMemberTypes),
                Parse(Get(EditorWrapperTypeNames, FileWrapperTypeNames, MsBuildWrapperTypeNames), DefaultWrapperTypeNames),
                ParsePathPrefixes(Get(EditorExcludePathPrefixes, FileExcludePathPrefixes, MsBuildExcludePathPrefixes)));
        }

        public bool IsPathExcluded(string? filePath)
        {
            if (ExcludePathPrefixes.Length == 0 || string.IsNullOrEmpty(filePath))
            {
                return false;
            }

            var normalized = filePath!.Replace('\\', '/');

            foreach (var prefix in ExcludePathPrefixes)
            {
                if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || normalized.IndexOf("/" + prefix, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        static ImmutableHashSet<string> Parse(string? raw, string[] defaults)
        {
            if (raw == null)
            {
                return ImmutableHashSet.Create(StringComparer.Ordinal, defaults);
            }

            var values = raw
                .Split(new[] { ';', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToArray();

            if (values.Length == 0)
            {
                return ImmutableHashSet.Create(StringComparer.Ordinal, defaults);
            }

            if (values.Length == 1 && string.Equals(values[0], "none", StringComparison.OrdinalIgnoreCase))
            {
                return ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal);
            }

            return ImmutableHashSet.Create(StringComparer.Ordinal, values);
        }

        static ImmutableArray<string> ParsePathPrefixes(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return ImmutableArray<string>.Empty;
            }

            var values = raw!
                .Split(new[] { ';', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Replace('\\', '/').TrimStart('/'))
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();

            if (values.Length == 1 && string.Equals(values[0], "none", StringComparison.OrdinalIgnoreCase))
            {
                return ImmutableArray<string>.Empty;
            }

            return values;
        }

        static FileConfig LoadFileConfig(string? filePath, ConcurrentDictionary<string, FileConfig>? cache)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                return FileConfig.Empty;
            }

            var directory = Path.GetDirectoryName(filePath);

            if (string.IsNullOrEmpty(directory))
            {
                return FileConfig.Empty;
            }

            if (cache == null)
            {
                return FindFileConfig(directory!);
            }

            return cache.GetOrAdd(directory!, FindFileConfig);
        }

        static FileConfig FindFileConfig(string directory)
        {
            var current = directory;

            while (!string.IsNullOrEmpty(current))
            {
                var candidate = Path.Combine(current!, ConfigFileName);

                if (File.Exists(candidate))
                {
                    return FileConfig.TryLoad(candidate);
                }

                current = Path.GetDirectoryName(current!);
            }

            return FileConfig.Empty;
        }
    }

    internal sealed class FileConfig
    {
        public static readonly FileConfig Empty = new FileConfig(ImmutableDictionary<string, string>.Empty);

        readonly ImmutableDictionary<string, string> _values;

        FileConfig(ImmutableDictionary<string, string> values)
        {
            _values = values;
        }

        public bool TryGetValue(string key, out string value) => _values.TryGetValue(key, out value!);

        public static FileConfig TryLoad(string path)
        {
            try
            {
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var line in File.ReadAllLines(path))
                {
                    var trimmed = line.Trim();

                    if (trimmed.Length == 0 || trimmed.StartsWith("#"))
                    {
                        continue;
                    }

                    var separatorIndex = trimmed.IndexOf('=');

                    if (separatorIndex <= 0)
                    {
                        continue;
                    }

                    var key = trimmed.Substring(0, separatorIndex).Trim();
                    var value = trimmed.Substring(separatorIndex + 1).Trim();

                    if (key.Length > 0)
                    {
                        values[key] = value;
                    }
                }

                return new FileConfig(values.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase));
            }
            catch
            {
                return Empty;
            }
        }
    }
}
