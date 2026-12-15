using System.Xml.Linq;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ra3.BattleNet.Metadata.Tests;

[TestClass]
public class AppUpdateManifestTests
{
    [TestMethod]
    public void Build_ExplicitSelection_ProjectsOnlyTheSelectedLeafAndPreservesLegacyRoot()
    {
        using var workspace = new TestWorkspace();
        MetadataBuilder.Build(workspace.Source, workspace.Baseline);
        workspace.SelectApp();
        MetadataBuilder.Build(workspace.Source, workspace.Output);

        var baselineFiles = Directory.GetFiles(workspace.Baseline, "*", SearchOption.AllDirectories);
        Directory.GetFiles(workspace.Output, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(workspace.Output, p))
            .Should().BeEquivalentTo(baselineFiles.Select(p => Path.GetRelativePath(workspace.Baseline, p)));

        var oldRoot = Path.Combine(workspace.Output, "metadata.xml");
        File.ReadAllBytes(oldRoot).Should().Equal(File.ReadAllBytes(Path.Combine(workspace.Baseline, "metadata.xml")));
        var oldMeta = MetadataReader.Read(oldRoot).Root;
        var oldApp = oldMeta.Applications().Single();
        oldApp.Version.Should().Be("1.0"); // The selected update must follow Current, not Application.Version.
        var oldPackage = oldApp.Package("1.1")!;
        var stub = oldMeta.ManifestRegistration(oldPackage.ManifestId!)!;
        stub.Children.Should().BeEmpty(); // Never put new nodes under a Source-bearing external stub.
        var leafPath = MetadataResourceUri.Resolve(oldRoot, stub.Get("Source")!).LocalPath;
        var leaf = XDocument.Load(leafPath).Root!.Elements("Manifest").Single();
        var projected = leaf.Elements("Sources").Single().Elements("Source").Single();

        var origin = new Uri("https://mirror.example/metadata/metadata.xml");
        var endpoint = oldApp.ResolveUpdaterEndpoint(origin)!;
        ((string?)projected.Attribute("Type")).Should().Be("UPDATER");
        ((string?)projected.Attribute("Version")).Should().Be("1.1");
        ((string?)projected.Attribute("Source")).Should().Be("update/manifest-1.1.xml");
        MetadataResourceUri.Resolve(origin.AbsoluteUri, (string)projected.Attribute("Source")!).AbsoluteUri.Should().Be(endpoint.ManifestUrl);
        ((string?)projected.Attribute("BaseUrl")).Should().Be(endpoint.BaseUrl);
        ((string?)projected.Attribute("FallbackBaseUrl")).Should().Be(endpoint.FallbackBaseUrl);
        ((string?)projected.Attribute("DisplayName")).Should().Be("自更新");
        ((string?)projected.Attribute("Hash")).Should().Be("AAAAAAAA");
        ((string?)projected.Attribute("Size")).Should().Be("739");
        ((string?)projected.Attribute("ReleaseDate")).Should().Be("2026-12-14");
        ((string?)projected.Attribute("Commit")).Should().Be("v1.1");
        var originalLeaf = XDocument.Load(Path.Combine(workspace.Baseline,
            Path.GetRelativePath(workspace.Output, leafPath))).Root!.Elements("Manifest").Single();
        leaf.Element("Sources")!.Remove();
        XNode.DeepEquals(leaf, originalLeaf).Should().BeTrue();
    }

    [TestMethod]
    [DataRow(false, "找不到唯一的完整包")]
    [DataRow(true, "只能在首个 UpdateKind")]
    public void Build_InvalidSelection_ClearsOutput(bool second, string message)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp(second ? "different" : "self");
        if (!second)
        {
            var appPath = Path.Combine(workspace.Source, "apps", "test", "test.xml");
            var app = XDocument.Load(appPath);
            app.Descendants("Package").Single().SetAttributeValue("Version", "1.2");
            app.Save(appPath);
        }

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage($"*{message}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    public void Build_ActiveAppsWithEqualVersions_ProjectTheirOwnEndpointsAndOnlyTheirOwnLeaves()
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.AddContentApp();
        MetadataBuilder.Build(workspace.Source, workspace.Output);
        var rootPath = Path.Combine(workspace.Output, "metadata.xml");
        var root = MetadataReader.Read(rootPath).Root;
        var origin = new Uri("https://mirror.example/channel/metadata.xml");

        var actual = new Dictionary<string, string>();
        foreach (var app in root.Applications())
        {
            var legacy = app.ResolveUpdaterEndpoint(origin)!;
            legacy.Version.Should().Be("1.1");
            var id = app.Package(legacy.Version)!.ManifestId!;
            var url = root.ManifestRegistration(id)!.Get("Source")!;
            var leaf = XDocument.Load(MetadataResourceUri.Resolve(rootPath, url).LocalPath);
            var newSource = leaf.Root!.Elements("Manifest").Single().Elements("Sources").Single().Elements("Source").Single();
            ((string?)newSource.Attribute("Type")).Should().Be("UPDATER");
            ((string?)newSource.Attribute("Version")).Should().Be(legacy.Version);
            MetadataResourceUri.Resolve(origin.AbsoluteUri, (string)newSource.Attribute("Source")!).AbsoluteUri.Should().Be(legacy.ManifestUrl);
            ((string?)newSource.Attribute("BaseUrl")).Should().Be(legacy.BaseUrl);
            ((string?)newSource.Attribute("FallbackBaseUrl")).Should().Be(legacy.FallbackBaseUrl);
            actual.Add(app.Id, legacy.ManifestUrl);
        }
        actual["TestApp"].Should().Be("https://mirror.example/channel/update/manifest-1.1.xml");
        actual["content"].Should().Be("https://content.example/update-1.1.xml");
    }

    [TestMethod]
    [DataRow("Source", "file:///local/manifest.xml")]
    [DataRow("Source", "https://user@example.invalid/manifest.xml")]
    [DataRow("BaseUrl", "/relative/")]
    [DataRow("FallbackBaseUrl", "https://user@example.invalid/")]
    public void Build_OptInRejectsEndpointDesktopWouldDiscard(string attribute, string value)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.UpdateSelectedLine(kind =>
            (attribute == "Source" ? kind.Element("Updater")! : kind).SetAttributeValue(attribute, value));
        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage($"*UPDATER {attribute}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    public void Build_InactiveMarkerKeepsByteIdenticalOutput()
    {
        using var workspace = new TestWorkspace();
        MetadataBuilder.Build(workspace.Source, workspace.Baseline);
        workspace.UpdateSelectedLine(kind => kind.SetAttributeValue("PublishInManifest", false));
        MetadataBuilder.Build(workspace.Source, workspace.Output);

        foreach (var path in Directory.GetFiles(workspace.Baseline, "*", SearchOption.AllDirectories))
            File.ReadAllBytes(Path.Combine(workspace.Output, Path.GetRelativePath(workspace.Baseline, path)))
                .Should().Equal(File.ReadAllBytes(path));
    }

    [TestMethod]
    public void Build_RejectsUpdatingTwoAppsThroughASharedLeaf()
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.AddContentApp(shared: true);

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage("*不能与其他应用或模组共享更新来源*");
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
                      <Updater Version="1.1" Source="update/manifest-1.1.xml" Hash="AAAAAAAA" Size="739" ReleaseDate="2026-12-14" Commit="v1.1" />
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

        internal void SelectApp(string kind = "self")
        {
            var path = Path.Combine(Source, "apps", "test", "test.xml");
            var app = XDocument.Load(path);
            app.Descendants("UpdateKind").Single(e => (string?)e.Attribute("ID") == kind)
                .SetAttributeValue("PublishInManifest", true);
            app.Save(path);
        }

        internal void UpdateSelectedLine(Action<XElement> update)
        {
            var path = Path.Combine(Source, "apps", "test", "test.xml");
            var xml = XDocument.Load(path);
            update(xml.Descendants("UpdateKind").First());
            xml.Save(path);
        }

        internal void AddContentApp(bool shared = false)
        {
            var dir = Path.Combine(Source, "apps", "test");
            var path = Path.Combine(dir, "test.xml");
            var xml = XDocument.Load(path);
            var root = xml.Root!;
            var content = new XElement(root.Element("Application")!);
            content.SetAttributeValue("ID", "content");
            var kind = content.Elements("UpdateKind").First();
            kind.SetAttributeValue("BaseUrl", "https://content.example/files/");
            kind.SetAttributeValue("FallbackBaseUrl", "https://mirror.example/content/");
            kind.Element("Updater")!.SetAttributeValue("Source", "https://content.example/update-1.1.xml");
            kind.Element("Updater")!.SetAttributeValue("Hash", "BBBBBBBB");
            if (!shared)
            {
                var leaf = XDocument.Load(Path.Combine(dir, "leaf.xml"));
                leaf.Root!.Element("Manifest")!.SetAttributeValue("ID", "content-1.1");
                leaf.Save(Path.Combine(dir, "content-leaf.xml"));
                root.Element("Includes")!.Add(new XElement("Include", new XAttribute("Source", "content-leaf.xml")));
                content.Descendants("Manifest").Single().Value = "content-1.1";
            }
            root.Add(content);
            xml.Save(path);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
