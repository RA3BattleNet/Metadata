using System.Security.Cryptography;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ra3.BattleNet.Metadata.Tests;

[TestClass]
public class ModPatchCatalogTests
{
    private static readonly string BaseHash = new('A', 64);
    private static readonly string PatchHash = new('B', 64);
    private static readonly string TargetHash = new('C', 64);

    [TestMethod]
    public void Build_PublishesBoundIndexWithoutChangingLegacyFiles()
    {
        using var workspace = new Workspace();
        MetadataBuilder.Build(workspace.Source, workspace.Output);
        var rootPath = Path.Combine(workspace.Output, "metadata.xml");
        var leafPath = Path.Combine(workspace.Output, "mod-v2.xml");
        var legacyRoot = File.ReadAllBytes(rootPath);
        var legacyLeaf = File.ReadAllBytes(leafPath);
        File.Exists(workspace.Index).Should().BeFalse();

        Sample().Save(workspace.Catalog);
        MetadataBuilder.Build(workspace.Source, workspace.Output);
        File.ReadAllBytes(rootPath).Should().Equal(legacyRoot);
        File.ReadAllBytes(leafPath).Should().Equal(legacyLeaf);

        var published = XDocument.Load(workspace.Index).Root!;
        ((string?)published.Attribute("Version")).Should().Be("1");
        var package = published.Element("Package")!;
        ((string?)package.Attribute("ManifestId")).Should().Be("mod-v2/manifest");
        ((string?)package.Attribute("ManifestSha256")).Should().Be(Convert.ToHexString(SHA256.HashData(legacyLeaf)));
        var patch = package.Element("Patch")!;
        ((string?)patch.Attribute("LegacyHash")).Should().Be("3507CD54");
        ((string?)patch.Attribute("LegacyHashAlgorithm")).Should().Be("CRC32C");
        ((string?)patch.Element("Artifact")!.Attribute("Sha256")).Should().Be(PatchHash);
        ((long?)patch.Element("Target")!.Attribute("Size")).Should().Be(500); // 完整下载 320，解压后 500
        MetadataReader.Read(rootPath).Root.Mods().Single().Packages.Single().Version.Should().Be("2.0");
    }

    [DataTestMethod]
    [DataRow("unknown-version", "没有发布版本")]
    [DataRow("path", "普通相对路径")]
    [DataRow("file", "恰好有一个匹配文件")]
    [DataRow("big-patch", "小于完整下载")]
    [DataRow("bad-hash", "SHA-256")]
    [DataRow("duplicate", "基包 SHA-256 重复")]
    [DataRow("recursive", "不支持的属性或内容")]
    [DataRow("bad-url", "HTTP(S)")]
    public void Build_RejectsInvalidPatchAndClearsOutput(string mutation, string error)
    {
        using var workspace = new Workspace();
        var xml = Sample();
        var package = xml.Element("Package")!;
        var patch = package.Element("Patch")!;
        var artifact = patch.Element("Artifact")!;
        switch (mutation)
        {
            case "unknown-version": package.SetAttributeValue("Version", "9.9"); break;
            case "path": patch.SetAttributeValue("RelativePath", "../private"); break;
            case "file": patch.SetAttributeValue("FileName", "not-in-manifest.big"); break;
            case "big-patch": artifact.SetAttributeValue("Size", 320); break;
            case "bad-hash": patch.Element("Target")!.SetAttributeValue("Sha256", "1234"); break;
            case "duplicate": package.Add(new XElement(patch)); break;
            case "recursive": artifact.Add(new XElement("Patch")); break;
            case "bad-url": artifact.Element("Source")!.SetAttributeValue("Url", "file:///other"); break;
            default: Assert.Fail("mutation not handled"); break;
        }
        xml.Save(workspace.Catalog);
        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage($"*{error}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    private static XElement Sample() => new("ModPatchCatalog", new XAttribute("Version", "1"),
        new XElement("Package", new XAttribute("ModId", "Example"), new XAttribute("Version", "2.0"),
            new XElement("Patch", new XAttribute("RelativePath", "/"), new XAttribute("FileName", "example.big"),
                new XAttribute("Algorithm", "hdiffpatch"),
                new XElement("Base", new XAttribute("Sha256", BaseHash), new XAttribute("Size", 450)),
                new XElement("Artifact", new XAttribute("Sha256", PatchHash), new XAttribute("Size", 6),
                    new XElement("Source", new XAttribute("Type", "HTTP"),
                        new XAttribute("Url", "https://example.invalid/patch.hdiff"))),
                new XElement("Target", new XAttribute("Sha256", TargetHash), new XAttribute("Size", 500)))));

    private sealed class Workspace : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory("mod-patch-tests-").FullName;
        internal string Source => Path.Combine(_path, "source");
        internal string Output => Path.Combine(_path, "output");
        internal string Catalog => Path.Combine(Source, ModPatchCatalogPublisher.FileName);
        internal string Index => Path.Combine(Output, ModPatchCatalogPublisher.FileName);

        public Workspace()
        {
            Directory.CreateDirectory(Source);
            var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Metadata"));
            foreach (var name in new[] { SchemaValidator.SourceSchemaFileName, SchemaValidator.PublishSchemaFileName })
                File.Copy(Path.Combine(repo, name), Path.Combine(Source, name));
            File.WriteAllText(Path.Combine(Source, "metadata.xml"), """
                <Metadata SchemaVersion="1.0">
                  <Includes><Include Source="mod-v2.xml"/></Includes>
                  <Mod ID="Example">
                    <CurrentVersion>2.0</CurrentVersion>
                    <DisplayName Language="zh">示例</DisplayName>
                    <DisplayName Language="en">Example</DisplayName>
                    <Packages><Package Version="2.0"><Manifest>manifest</Manifest></Package></Packages>
                  </Mod>
                </Metadata>
                """);
            File.WriteAllText(Path.Combine(Source, "mod-v2.xml"), """
                <Metadata>
                  <Manifest ID="manifest" HashAlgorithm="CRC32C">
                    <File Hash="3507CD54" Size="320" DownloadName="example.zst" Compression="zstd">
                      <FileName>example.big</FileName><RelativePath>/</RelativePath><KindOf>MOD;</KindOf>
                      <Sources><Source Type="HTTP" Url="https://example.invalid/example.zst"/></Sources>
                    </File>
                  </Manifest>
                </Metadata>
                """);
        }

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
