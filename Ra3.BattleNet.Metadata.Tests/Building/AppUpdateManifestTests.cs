using System.Security.Cryptography;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ra3.BattleNet.Metadata.Tests;

[TestClass]
public class AppUpdateManifestTests
{
    [TestMethod]
    public void Build_ExplicitSelection_ProjectsCurrentKindWithoutChangingLegacyFiles()
    {
        using var workspace = new TestWorkspace();
        MetadataBuilder.Build(workspace.Source, workspace.Baseline);
        File.Exists(Path.Combine(workspace.Baseline, AppUpdateManifestPublisher.FileName)).Should().BeFalse();

        workspace.SelectApp();
        MetadataBuilder.Build(workspace.Source, workspace.Output);

        var baselineFiles = Directory.GetFiles(workspace.Baseline, "*", SearchOption.AllDirectories);
        Directory.GetFiles(workspace.Output, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(workspace.Output, p))
            .Should().BeEquivalentTo(baselineFiles.Select(p => Path.GetRelativePath(workspace.Baseline, p))
                .Append(AppUpdateManifestPublisher.FileName));
        foreach (var path in baselineFiles)
            File.ReadAllBytes(Path.Combine(workspace.Output, Path.GetRelativePath(workspace.Baseline, path)))
                .Should().Equal(File.ReadAllBytes(path));

        var oldRoot = Path.Combine(workspace.Output, "metadata.xml");
        var oldMeta = MetadataReader.Read(oldRoot).Root;
        var oldApp = oldMeta.Applications().Single();
        oldApp.Version.Should().Be("1.0");
        var oldPackage = oldApp.Package("1.1")!;
        var oldLeaf = MetadataResourceUri.Resolve(oldRoot, oldMeta.ManifestRegistration(oldPackage.ManifestId!)!.Get("Source")!);
        var oldManifest = XDocument.Load(oldLeaf.LocalPath).Root!.Elements("Manifest").Single();
        var oldKind = XDocument.Load(oldRoot).Root!.Elements("Application").Single().Elements("UpdateKind").First();

        var catalog = XDocument.Load(Path.Combine(workspace.Output, AppUpdateManifestPublisher.FileName)).Root!;
        catalog.Name.LocalName.Should().Be("AppUpdateManifests");
        ((string?)catalog.Attribute("Version")).Should().Be("1");
        var selected = catalog.Elements("Application").Single();
        ((string?)selected.Attribute("ID")).Should().Be("TestApp");
        ((string?)selected.Attribute("Version")).Should().Be("1.1");
        ((string?)selected.Attribute("LegacyManifestSha256")).Should()
            .Be(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(oldLeaf.LocalPath))));
        var manifest = selected.Elements("Manifest").Single();
        ((string?)manifest.Attribute("ID")).Should().Be(oldPackage.ManifestId);

        var projectedKind = manifest.Elements("UpdateKind").Single();
        XNode.DeepEquals(projectedKind, oldKind).Should().BeTrue();
        var origin = new Uri("https://mirror.example/metadata/metadata.xml");
        var updaterSource = (string?)projectedKind.Elements("Updater").Single().Attribute("Source");
        updaterSource.Should().Be("update/manifest-1.1.xml");
        MetadataResourceUri.Resolve(origin.AbsoluteUri, updaterSource!).AbsoluteUri.Should()
            .Be(oldApp.ResolveUpdaterEndpoint(origin)!.ManifestUrl);
        projectedKind.Remove();
        XNode.DeepEquals(manifest, oldManifest).Should().BeTrue();
    }

    [TestMethod]
    [DataRow("Unknown", "找不到唯一的 Application")]
    [DataRow("TestApp", "找不到唯一的完整包")]
    public void Build_InvalidSelection_ClearsOutput(string appId, string message)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp(appId);
        var appPath = Path.Combine(workspace.Source, "apps", "test", "test.xml");
        if (appId == "TestApp")
        {
            var app = File.ReadAllText(appPath).Replace("<Package Version=\"1.1\">", "<Package Version=\"1.2\">");
            File.WriteAllText(appPath, app);
        }

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);

        build.Should().Throw<InvalidOperationException>().WithMessage($"*{message}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    private sealed class TestWorkspace : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"app-manifest-{Guid.NewGuid():N}");
        internal string Source => Path.Combine(_root, "source");
        internal string Baseline => Path.Combine(_root, "baseline");
        internal string Output => Path.Combine(_root, "output");

        internal TestWorkspace()
        {
            var appDir = Path.Combine(Source, "apps", "test");
            Directory.CreateDirectory(appDir);
            var schemaDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Metadata"));
            foreach (var schema in new[] { SchemaValidator.SourceSchemaFileName, SchemaValidator.PublishSchemaFileName })
                File.Copy(Path.Combine(schemaDir, schema), Path.Combine(Source, schema));
            File.WriteAllText(Path.Combine(Source, "metadata.xml"), """
                <Metadata SchemaVersion="1.0">
                  <Includes><Include Source="apps/test/test.xml" /></Includes>
                </Metadata>
                """);
            File.WriteAllText(Path.Combine(appDir, "test.xml"), """
                <Metadata>
                  <Includes><Include Source="leaf.xml" /></Includes>
                  <Application ID="TestApp">
                    <Version>1.0</Version>
                    <DisplayName Language="zh">假应用</DisplayName>
                    <DisplayName Language="en">Test App</DisplayName>
                    <Packages>
                      <Package Version="1.1"><Manifest>full-1.1</Manifest></Package>
                    </Packages>
                    <Posts />
                    <UpdateKind ID="self" DisplayName="自更新" Current="1.1"
                                BaseUrl="https://example.test/self/" FallbackBaseUrl="https://mirror.example/self/">
                      <Updater Version="1.1" Source="update/manifest-1.1.xml" Hash="AAAAAAAA" Size="739" />
                    </UpdateKind>
                    <UpdateKind ID="different" DisplayName="不是旧客户端选中的更新线" Current="9.9">
                      <Updater Version="9.9" Source="https://example.test/different.xml" />
                    </UpdateKind>
                  </Application>
                </Metadata>
                """);
            File.WriteAllText(Path.Combine(appDir, "leaf.xml"), """
                <Metadata>
                  <Manifest ID="full-1.1" HashAlgorithm="CRC32C">
                    <File Hash="3507CD54" Size="120">
                      <FileName>TestApp_Setup.exe</FileName>
                      <RelativePath>/</RelativePath>
                      <KindOf>APPLICATION</KindOf>
                      <Sources><Source Type="HTTP" Url="https://example.test/setup.exe" /></Sources>
                    </File>
                  </Manifest>
                </Metadata>
                """);
        }

        internal void SelectApp(string id = "TestApp") =>
            File.WriteAllText(Path.Combine(Source, AppUpdateManifestPublisher.FileName), $"""
                <AppUpdateManifestSelection Version="1">
                  <Application ID="{id}" />
                </AppUpdateManifestSelection>
                """);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
