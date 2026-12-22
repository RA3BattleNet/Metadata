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
        var strategies = leaf.Elements("Sources").Single().Elements("Source").ToArray();
        strategies.Select(s => (string?)s.Attribute("Type")).Should().Equal("UPDATER", "FULL");
        XNode.DeepEquals(strategies[1], new XElement("Source", new XAttribute("Type", "FULL"))).Should().BeTrue();
        var projected = strategies[0];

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
            var entries = leaf.Root!.Elements("Manifest").Single().Elements("Sources").Single().Elements("Source");
            var newSource = entries.Single(e => (string?)e.Attribute("Type") == "UPDATER");
            entries.Select(e => (string?)e.Attribute("Type")).Should().Equal(
                app.Id == "content" ? ["FULL", "UPDATER"] : ["UPDATER", "FULL"]);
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
        workspace.UpdateSelectedLine(kind =>
        {
            kind.SetAttributeValue("PublishInManifest", false);
            kind.SetAttributeValue("SourceOrder", "FULL UPDATER");
        });
        MetadataBuilder.Build(workspace.Source, workspace.Output);

        foreach (var path in Directory.GetFiles(workspace.Baseline, "*", SearchOption.AllDirectories))
            File.ReadAllBytes(Path.Combine(workspace.Output, Path.GetRelativePath(workspace.Baseline, path)))
                .Should().Equal(File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow("UPDATER FULL")]
    [DataRow("FULL UPDATER")]
    public void Build_OrderedSources_MultipleFilesKeptAndAuthoringOptionsRemoved(string order)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.UpdateSelectedLine(kind => kind.SetAttributeValue("SourceOrder", order));
        workspace.EditLeaf(manifest =>
        {
            var extra = new XElement(manifest.Element("File")!);
            extra.Element("FileName")!.Value = "extra.zip";
            extra.Element("Sources")!.Add(new XElement("Source", new XAttribute("Type", "BT"),
                new XAttribute("Url", "https://example.test/extra.torrent")));
            manifest.Add(extra);
        });
        MetadataBuilder.Build(workspace.Source, workspace.Output);
        var path = Path.Combine(workspace.Output, "metadata.xml");
        var root = MetadataReader.Read(path).Root;
        var id = root.Applications().Single().Package("1.1")!.ManifestId!;
        var url = root.ManifestRegistration(id)!.Get("Source")!;
        var manifest = XDocument.Load(MetadataResourceUri.Resolve(path, url).LocalPath).Root!.Element("Manifest")!;
        var strategies = manifest.Element("Sources")!.Elements("Source").ToArray();
        strategies.Select(s => (string?)s.Attribute("Type")).Should().Equal(order.Split(' '));
        strategies.Single(s => (string?)s.Attribute("Type") == "FULL").Attributes().Should().ContainSingle();
        manifest.Elements("File").Should().HaveCount(2);
        manifest.Elements("File").Last().Element("Sources")!.Elements()
            .Select(s => (string?)s.Attribute("Type")).Should().Equal("HTTP", "BT");
        File.ReadAllText(path).Should().NotContain("SourceOrder").And.NotContain("PublishInManifest");
    }

    [TestMethod]
    [DataRow("FULL FULL")]
    [DataRow("UPDATER")]
    [DataRow("FULL PATCH")]
    [DataRow("FULL UPDATER FULL")]
    public void Build_DuplicatedMissingOrUnknownStrategy_FailsClosed(string order)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.UpdateSelectedLine(kind => kind.SetAttributeValue("SourceOrder", order));
        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage("*SourceOrder*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("empty", "FULL 需要含 CRC32C 或 SHA256 的完整文件")]
    [DataRow("missing-size", "FULL 文件缺少有效的大小、哈希或压缩方式")]
    [DataRow("duplicate-download", "FULL 下载文件名无效或重复")]
    [DataRow("credentials", "FULL 需要每个 File 含无凭据的 HTTP/BT 来源")]
    [DataRow("relative-bt", "FULL 需要每个 File 含无凭据的 HTTP/BT 来源")]
    [DataRow("none-algorithm", "FULL 需要含 CRC32C 或 SHA256 的完整文件")]
    [DataRow("md5-algorithm", "FULL 需要含 CRC32C 或 SHA256 的完整文件")]
    public void Build_RejectsFullWithoutAUsableFileList(string error, string message)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.EditLeaf(manifest =>
        {
            var file = manifest.Element("File")!;
            var source = file.Element("Sources")!.Element("Source")!;
            switch (error)
            {
                case "empty": file.Remove(); break;
                case "missing-size": file.Attribute("Size")!.Remove(); break;
                case "duplicate-download":
                    var extra = new XElement(file);
                    extra.Element("FileName")!.Value = "readme.txt";
                    extra.Element("RelativePath")!.Value = "extra";
                    extra.SetAttributeValue("DownloadName", "TestApp_Setup.exe");
                    manifest.Add(extra);
                    break;
                case "credentials": source.SetAttributeValue("Url", "https://user@example.test/setup.exe"); break;
                case "relative-bt":
                    source.SetAttributeValue("Type", "BT");
                    source.SetAttributeValue("Url", "relative.torrent");
                    break;
                case "none-algorithm":
                    manifest.SetAttributeValue("HashAlgorithm", "None");
                    file.Attribute("Hash")!.Remove();
                    break;
                case "md5-algorithm":
                    manifest.SetAttributeValue("HashAlgorithm", "MD5");
                    file.SetAttributeValue("Hash", "0123456789ABCDEF0123456789ABCDEF");
                    break;
                default: Assert.Fail("Unknown mutation"); break;
            }
        });
        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage($"*{message}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("TestApp", "TestApp.zip", "桌面安装包必须恰好包含一个安装器")]
    [DataRow("TestApp", "TestApp.msi", "桌面安装包必须恰好包含一个安装器")]
    [DataRow("content", "TestApp_Setup.exe", "内容完整包的每个文件都应解压为 ZIP")]
    [DataRow("content", "payload.bin", "内容完整包的每个文件都应解压为 ZIP")]
    public void Build_RejectsFullWithUnsupportedInstallFiles(string appId, string fileName, string message)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        var leaf = "leaf.xml";
        if (appId == "content")
        {
            workspace.AddContentApp();
            leaf = "content-leaf.xml";
        }
        workspace.EditLeaf(manifest => manifest.Element("File")!.Element("FileName")!.Value = fileName, leaf);

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage($"*FULL {message}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    public void Build_RejectsFullDesktopPackageWithTwoExecutables()
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.EditLeaf(manifest =>
        {
            var extra = new XElement(manifest.Element("File")!);
            extra.Element("FileName")!.Value = "Second.exe";
            extra.Element("RelativePath")!.Value = "tools";
            manifest.Add(extra);
        });

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage("*FULL 桌面安装包必须恰好包含一个安装器*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("data", "/data")]
    [DataRow("Data", "/data")]
    [DataRow("data/sub", "data\\sub")]
    [DataRow("data", "data/")]
    [DataRow("data", "DATA/")]
    [DataRow("data/./sub", "data/sub")]
    [DataRow("data//sub", "data/sub")]
    [DataRow("data/../data", "data")]
    public void Build_RejectsNormalizedDuplicateOutputPaths(string first, string second)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.AddContentApp();
        workspace.EditLeaf(manifest =>
        {
            var file = manifest.Element("File")!;
            file.Element("RelativePath")!.Value = first;
            var extra = new XElement(file);
            extra.SetAttributeValue("DownloadName", "copy.zip.zst");
            extra.Element("RelativePath")!.Value = second;
            manifest.Add(extra);
        }, "content-leaf.xml");

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage("*FULL 安装输出路径越出目录或重复*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("data/../../outside")]
    [DataRow("/../outside")]
    [DataRow("data/../../../outside")]
    public void Build_RejectsOutputPathEscapingInstallDirectory(string relativePath)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.EditLeaf(manifest => manifest.Element("File")!.Element("RelativePath")!.Value = relativePath);

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage("*FULL 安装输出路径越出目录或重复*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("sub/TestApp_Setup.exe", null, "安装文件名无效")]
    [DataRow("TestApp_Setup.exe", "..", "下载文件名无效或重复")]
    [DataRow("TestApp_Setup.exe", "bad:name.bin", "下载文件名无效或重复")]
    public void Build_RejectsInvalidInstallOrDownloadNames(string fileName, string? downloadName, string message)
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.EditLeaf(manifest =>
        {
            var file = manifest.Element("File")!;
            file.Element("FileName")!.Value = fileName;
            if (downloadName is not null)
                file.SetAttributeValue("DownloadName", downloadName);
        });

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage($"*FULL {message}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    public void Build_AcceptsContentZipFilesAndDesktopAuxiliaryFiles()
    {
        using var workspace = new TestWorkspace();
        workspace.SelectApp();
        workspace.AddContentApp();
        workspace.EditLeaf(manifest =>
        {
            var file = manifest.Element("File")!;
            file.Element("FileName")!.Value = "PartA.zip";
            file.SetAttributeValue("DownloadName", "PartA.zip.zst");
            file.SetAttributeValue("Compression", "zstd");
            var extra = new XElement(file);
            extra.Element("FileName")!.Value = "PartB.zip";
            extra.SetAttributeValue("DownloadName", "PartB.zip.zst");
            extra.Element("Sources")!.Element("Source")!.SetAttributeValue("Url", "https://example.test/part-b.zip.zst");
            manifest.Add(extra);
        }, "content-leaf.xml");
        workspace.EditLeaf(manifest =>
        {
            manifest.SetAttributeValue("HashAlgorithm", "SHA256");
            var file = manifest.Element("File")!;
            file.SetAttributeValue("Hash", "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF");
            var extra = new XElement(file);
            extra.Element("FileName")!.Value = "readme.txt";
            extra.Element("RelativePath")!.Value = "docs";
            manifest.Add(extra);
        });

        MetadataBuilder.Build(workspace.Source, workspace.Output);

        var rootPath = Path.Combine(workspace.Output, "metadata.xml");
        var root = MetadataReader.Read(rootPath).Root;
        foreach (var app in root.Applications())
        {
            var id = app.Package("1.1")!.ManifestId!;
            var url = root.ManifestRegistration(id)!.Get("Source")!;
            var manifest = XDocument.Load(MetadataResourceUri.Resolve(rootPath, url).LocalPath).Root!.Element("Manifest")!;
            manifest.Elements("File").Should().HaveCount(2);
            manifest.Elements("Sources").Single().Elements("Source").Select(s => (string?)s.Attribute("Type"))
                .Should().Contain("FULL");
        }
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

        internal void EditLeaf(Action<XElement> edit, string file = "leaf.xml")
        {
            var path = Path.Combine(Source, "apps", "test", file);
            var xml = XDocument.Load(path);
            edit(xml.Root!.Element("Manifest")!);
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
            kind.SetAttributeValue("SourceOrder", "FULL UPDATER");
            kind.SetAttributeValue("FallbackBaseUrl", "https://mirror.example/content/");
            kind.Element("Updater")!.SetAttributeValue("Source", "https://content.example/update-1.1.xml");
            kind.Element("Updater")!.SetAttributeValue("Hash", "BBBBBBBB");
            if (!shared)
            {
                var leaf = XDocument.Load(Path.Combine(dir, "leaf.xml"));
                leaf.Root!.Element("Manifest")!.SetAttributeValue("ID", "content-1.1");
                leaf.Root!.Element("Manifest")!.Element("File")!.Element("FileName")!.Value = "TestContent.zip";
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
