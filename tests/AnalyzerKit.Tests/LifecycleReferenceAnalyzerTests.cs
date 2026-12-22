using Microsoft.CodeAnalysis;

namespace AnalyzerKit.Tests
{
    public class LifecycleReferenceAnalyzerTests
    {
        static Task<System.Collections.Immutable.ImmutableArray<Diagnostic>> Analyze(string source) =>
            AnalyzerTestHost.AnalyzeAsync(source);

        [Fact]
        public async Task Static_scene_field_reports_AK0001()
        {
            var diagnostics = await Analyze("""
                namespace App
                {
                    public static class Holder
                    {
                        static Fantasy.Scene? _scene;
                    }
                }
                """);

            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("AK0001", diagnostic.Id);
            Assert.Contains("Fantasy.Scene", diagnostic.GetMessage());
        }

        [Fact]
        public async Task Static_session_collection_property_reports_AK0001()
        {
            var diagnostics = await Analyze("""
                namespace App
                {
                    public class Registry
                    {
                        public static System.Collections.Generic.Dictionary<string, Fantasy.Network.Session> Sessions { get; } = new();
                    }
                }
                """);

            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("AK0001", diagnostic.Id);
            Assert.Contains("Fantasy.Network.Session", diagnostic.GetMessage());
        }

        [Fact]
        public async Task Entity_subclass_field_caching_scene_reports_AK0002()
        {
            var diagnostics = await Analyze("""
                namespace App
                {
                    public sealed class MyRuntime : Fantasy.Entitas.Entity
                    {
                        Fantasy.Scene? _scene;
                        Fantasy.Network.Session? _session;
                    }
                }
                """);

            Assert.Equal(2, diagnostics.Length);
            Assert.All(diagnostics, d => Assert.Equal("AK0002", d.Id));
        }

        [Fact]
        public async Task Wrapped_references_are_allowed()
        {
            var diagnostics = await Analyze("""
                namespace App
                {
                    public sealed class MyRuntime : Fantasy.Entitas.Entity
                    {
                        Hotfix.Common.EntityRef<Fantasy.Scene> _scene;
                        Hotfix.Common.SessionRef _session;
                    }

                    public static class Holder
                    {
                        static Hotfix.Common.EntityRef<Fantasy.Scene> _scene;
                        static Fantasy.EntityReference<Fantasy.Entitas.Entity> _entity;
                    }
                }
                """);

            Assert.DoesNotContain(diagnostics, d => d.Id is "AK0001" or "AK0002");
        }

        [Fact]
        public async Task Non_owner_instance_field_is_not_reported()
        {
            var diagnostics = await Analyze("""
                namespace App
                {
                    public sealed class PlainClass
                    {
                        Fantasy.Scene? _scene;
                    }
                }
                """);

            Assert.Empty(diagnostics);
        }

        [Fact]
        public async Task Editorconfig_can_override_tracked_and_owner_types()
        {
            var diagnostics = await AnalyzerTestHost.AnalyzeAsync("""
                namespace MyApp
                {
                    public class Context {}
                    public class Runtime : MyApp.ComponentBase {}
                    public class ComponentBase {}
                }
                namespace App
                {
                    public static class Holder
                    {
                        static MyApp.Context? _ctx;
                        static Fantasy.Scene? _scene;
                    }

                    public class Runtime : MyApp.ComponentBase
                    {
                        MyApp.Context? _ctx;
                    }
                }
                """, new Dictionary<string, string>
                {
                    ["analyzer_kit_tracked_types"] = "MyApp.Context",
                    ["analyzer_kit_owner_types"] = "MyApp.ComponentBase",
                    ["analyzer_kit_forbidden_owner_member_types"] = "MyApp.Context",
                });

            var ids = diagnostics.Select(d => d.Id).ToList();
            Assert.Equal(2, diagnostics.Length);
            Assert.Contains("AK0001", ids);
            Assert.Contains("AK0002", ids);
            Assert.DoesNotContain(diagnostics, d => d.GetMessage().Contains("Fantasy.Scene"));
        }

        [Fact]
        public async Task Msbuild_properties_are_supported_via_build_property_keys()
        {
            var diagnostics = await AnalyzerTestHost.AnalyzeAsync("""
                namespace MyApp { public class Context {} }
                namespace App
                {
                    public static class Holder
                    {
                        static MyApp.Context? _ctx;
                    }
                }
                """, globalConfig: new Dictionary<string, string>
                {
                    ["build_property.AnalyzerKitTrackedTypes"] = "MyApp.Context",
                });

            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("AK0001", diagnostic.Id);
        }

        [Fact]
        public async Task Configuration_can_disable_rules_with_none()
        {
            var diagnostics = await AnalyzerTestHost.AnalyzeAsync("""
                namespace App
                {
                    public static class Holder
                    {
                        static Fantasy.Scene? _scene;
                    }
                }
                """, new Dictionary<string, string>
                {
                    ["analyzer_kit_tracked_types"] = "none",
                });

            Assert.Empty(diagnostics);
        }

        [Fact]
        public async Task Derived_entity_type_static_field_is_tracked_via_base_chain()
        {
            var diagnostics = await Analyze("""
                namespace App
                {
                    public sealed class Room : Fantasy.Entitas.Entity {}
                    public static class Holder
                    {
                        static Room? _current;
                    }
                }
                """);

            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("AK0001", diagnostic.Id);
            Assert.Contains("Fantasy.Entitas.Entity", diagnostic.GetMessage());
        }

        [Fact]
        public async Task Analyzer_file_config_overrides_defaults()
        {
            var root = Path.Combine(Path.GetTempPath(), "analyzerkit-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                File.WriteAllText(Path.Combine(root, ".analyzerkit"), "tracked_types=MyApp.Context\n");

                var diagnostics = await AnalyzerTestHost.AnalyzeAsync("""
                    namespace MyApp { public class Context {} }
                    namespace App
                    {
                        public static class Holder
                        {
                            static MyApp.Context? _ctx;
                            static Fantasy.Scene? _scene;
                        }
                    }
                    """, path: Path.Combine(root, "Assets", "Foo.cs"));

                var diagnostic = Assert.Single(diagnostics);
                Assert.Equal("AK0001", diagnostic.Id);
                Assert.Contains("MyApp.Context", diagnostic.GetMessage());
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public async Task Exclude_path_prefixes_skips_matched_files()
        {
            var root = Path.Combine(Path.GetTempPath(), "analyzerkit-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                File.WriteAllText(Path.Combine(root, ".analyzerkit"), "exclude_path_prefixes=Library/PackageCache/\n");
                const string source = """
                    namespace App
                    {
                        public static class Holder
                        {
                            static Fantasy.Scene? _scene;
                        }
                    }
                    """;

                var packageDiagnostics = await AnalyzerTestHost.AnalyzeAsync(
                    source,
                    path: Path.Combine(root, "Library", "PackageCache", "com.fantasy", "Foo.cs"));
                var assetDiagnostics = await AnalyzerTestHost.AnalyzeAsync(
                    source,
                    path: Path.Combine(root, "Assets", "Scripts", "Foo.cs"));

                Assert.Empty(packageDiagnostics);
                Assert.Single(assetDiagnostics);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
