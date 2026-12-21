using System.Xml.Linq;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ra3.BattleNet.Metadata.Tests;

[TestClass]
public class ManifestPatchTests
{
    private const string BaseHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string PatchHash = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";
    private const string TargetHash = "FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210";

    [TestMethod]
    public void Build_PublishesInlinePatchWithoutChangingRootOrLegacyFileMetadata()
    {
        using var workspace = new Workspace();
        MetadataBuilder.Build(workspace.Source, workspace.Output);
        var rootPath = Path.Combine(workspace.Output, "metadata.xml");
        var leafPath = Path.Combine(workspace.Output, "mod-v2.xml");
        var rootBytes = File.ReadAllBytes(rootPath);
        var legacyXml = XDocument.Load(leafPath);
        workspace.AddPatch(file =>
        {
            var basis = file.Element("Sources")!.Elements("Source").Last().Element("Base")!.Element("File")!;
            basis.Element("FileName")!.Value = "COM0.big"; // COM1 through COM9 are reserved, COM0 is not.
            basis.Element("RelativePath")!.Value = "/archives/Game Files";
        });
        MetadataBuilder.Build(workspace.Source, workspace.Output);

        File.ReadAllBytes(rootPath).Should().Equal(rootBytes);
        Directory.GetFiles(workspace.Output, "*.xml", SearchOption.AllDirectories)
            .Select(Path.GetFileName).Should().BeEquivalentTo(["metadata.xml", "mod-v2.xml"]);
        var id = MetadataReader.Read(rootPath).Root.Mods().Single().Packages.Single().ManifestId!;
        var manifest = MetadataReader.Read(leafPath, new MetadataSourceOptions { SourceRoot = workspace.Output })
            .Root.ManifestRegistration(id)!.ToManifestEntry();
        var typed = manifest.Files.Single();
        typed.Hash.Should().Be("3507CD54");
        typed.Size.Should().Be(320);
        typed.Sources.Should().ContainSingle().Which.Type.Should().Be("HTTP");
        typed.Raw.Get("Sha256").Should().Be(TargetHash);
        typed.Raw.Get("InstalledSize").Should().Be("500");
        var source = typed.Raw.Find("Sources")!.Children.Single(node => node.Get("Type") == "PATCH");
        source.Get("Algorithm").Should().Be("HDiffPatch");
        source.Find("Base")!.Find("File")!.Find("FileName")!.Value.Should().Be("COM0.big");
        source.Find("Base")!.Find("File")!.Find("RelativePath")!.Value.Should().Be("/archives/Game Files");
        source.Find("Patch")!.Find("File")!.Get("Sha256").Should().Be(PatchHash);

        var xml = XDocument.Load(leafPath);
        var file = xml.Root!.Element("Manifest")!.Element("File")!;
        file.Attribute("Sha256")!.Remove();
        file.Attribute("InstalledSize")!.Remove();
        file.Element("Sources")!.Elements("Source").Single(s => (string?)s.Attribute("Type") == "PATCH").Remove();
        XNode.DeepEquals(legacyXml, xml).Should().BeTrue();
    }

    [TestMethod]
    [DataRow("HTTP", "BT")]
    [DataRow("BT", "HTTP")]
    [DataRow("HTTP", "BT HTTP BT")]
    [DataRow("BT", "HTTP BT HTTP")]
    public void Build_PreservesIndependentPatchMirrorsInDeclaredOrder(string fullType, string patchTypes)
    {
        using var workspace = new Workspace();
        var full = Mirror(fullType, "full", 0);
        var patches = patchTypes.Split(' ').Select((type, i) => Mirror(type, "patch", i)).ToArray();
        workspace.AddPatch(file =>
        {
            var sources = file.Element("Sources")!;
            var delta = sources.Elements("Source").Last();
            sources.Elements("Source").First().ReplaceWith(new XElement(full));
            var patchSources = delta.Element("Patch")!.Element("File")!.Element("Sources")!;
            patchSources.ReplaceNodes(patches.Select(source => new XElement(source)));
        });

        MetadataBuilder.Build(workspace.Source, workspace.Output);

        var rootPath = Path.Combine(workspace.Output, "metadata.xml");
        var leafPath = Path.Combine(workspace.Output, "mod-v2.xml");
        var publishedFile = XDocument.Load(leafPath).Root!.Element("Manifest")!.Element("File")!;
        var outer = publishedFile.Element("Sources")!.Elements("Source").ToArray();
        outer.Select(source => (string)source.Attribute("Type")!).Should().Equal([fullType, "PATCH"],
            "PATCH must not reorder or change complete-file sources");
        XNode.DeepEquals(full, outer[0]).Should().BeTrue();

        var artifact = outer[1].Element("Patch")!.Element("File")!;
        ((string?)artifact.Attribute("Sha256")).Should().Be(PatchHash);
        ((long?)artifact.Attribute("Size")).Should().Be(6);
        var builtMirrors = artifact.Element("Sources")!.Elements("Source").ToArray();
        builtMirrors.Select(source => ((string?)source.Attribute("Type"), (string?)source.Attribute("Url")))
            .Should().Equal(patches.Select(source => ((string?)source.Attribute("Type"), (string?)source.Attribute("Url"))));
        builtMirrors.Should().OnlyContain(source => source.Attributes().Count() == 2 && !source.HasElements,
            "mirrors share the artifact's one size and SHA-256 rather than defining their own");

        var id = MetadataReader.Read(rootPath).Root.Mods().Single().Packages.Single().ManifestId!;
        var typed = MetadataReader.Read(leafPath, new MetadataSourceOptions { SourceRoot = workspace.Output })
            .Root.ManifestRegistration(id)!.ToManifestEntry().Files.Single();
        var original = typed.Sources.Should().ContainSingle().Which;
        original.Type.Should().Be(fullType);
        original.Url.Should().Be((string)full.Attribute("Url")!);
        var rawMirrors = typed.Raw.Find("Sources")!.Children.Single(source => source.Get("Type") == "PATCH")
            .Find("Patch")!.Find("File")!.Find("Sources")!.Children;
        rawMirrors.Select(source => (source.Get("Type"), source.Get("Url")))
            .Should().Equal(patches.Select(source => ((string?)source.Attribute("Type"), (string?)source.Attribute("Url"))));
    }

    [TestMethod]
    public void Build_PreservesInterleavedSourcesAndLargerPatchFirst()
    {
        using var workspace = new Workspace();
        workspace.AddPatch(file =>
        {
            file.SetAttributeValue("RawHash", "ACE01234");
            var sources = file.Element("Sources")!;
            var larger = new XElement(sources.Elements("Source").Last());
            var basis = larger.Element("Base")!.Element("File")!;
            basis.Element("FileName")!.Value = "example-v0.big";
            basis.SetAttributeValue("Sha256", "F" + BaseHash[1..]);
            var patch = larger.Element("Patch")!.Element("File")!;
            patch.SetAttributeValue("Size", 42);
            patch.SetAttributeValue("Sha256", "0" + PatchHash[1..]);
            patch.Element("Sources")!.ReplaceNodes(Mirror("BT", "older", 0), Mirror("HTTP", "older", 1));
            sources.AddFirst(larger);
            sources.Add(Mirror("BT", "full", 1));
        });

        MetadataBuilder.Build(workspace.Source, workspace.Output);

        var leafPath = Path.Combine(workspace.Output, "mod-v2.xml");
        var expected = XDocument.Load(Path.Combine(workspace.Source, "mod-v2.xml")).Descendants("Sources").First();
        var published = XDocument.Load(leafPath).Descendants("Sources").First();
        XNode.DeepEquals(expected, published).Should().BeTrue();
        var id = MetadataReader.Read(Path.Combine(workspace.Output, "metadata.xml")).Root.Mods().Single().Packages.Single().ManifestId!;
        var typed = MetadataReader.Read(leafPath, new MetadataSourceOptions { SourceRoot = workspace.Output })
            .Root.ManifestRegistration(id)!.ToManifestEntry().Files.Single();
        var raw = typed.Raw.Find("Sources")!.Children;
        raw.Select(source => source.Get("Type")).Should().Equal(["PATCH", "HTTP", "PATCH", "BT"]);
        raw.Where(source => source.Get("Type") == "PATCH").Select(source => source.Find("Patch")!.Find("File")!.Get("Size"))
            .Should().Equal(["42", "6"]);
        typed.Sources.Select(source => source.Type).Should().Equal(["HTTP", "BT"]);
        typed.Hash.Should().Be("3507CD54");
        typed.RawHash.Should().Be("ACE01234");
        typed.RawHashAlgorithm.Should().Be("CRC32C");
        typed.Raw.Get("Sha256").Should().Be(TargetHash);
    }

    private static XElement Mirror(string type, string role, int index)
        => new("Source", new XAttribute("Type", type),
            new XAttribute("Url", $"https://{role}{index}.example.invalid/{role}{(type == "BT" ? ".torrent" : ".bin")}"));

    [TestMethod]
    [DataRow("base-path", "安全的 FileName 和 RelativePath")]
    [DataRow("base-name", "安全的 FileName 和 RelativePath")]
    [DataRow("patch-name", "需要安全的 FileName")]
    [DataRow("big-patch", "小于完整下载")]
    [DataRow("bad-target-hash", "File@Sha256", DisplayName = "Bad target SHA-256")]
    [DataRow("bad-base-hash", "Base/File")]
    [DataRow("bad-patch-hash", "Patch/File")]
    [DataRow("inconsistent-target-hash", "File@Sha256 与旧 File@Hash 不一致")]
    [DataRow("no-full", "至少一个 HTTP/BT")]
    [DataRow("wrong-case", "Algorithm=\"HDiffPatch\"")]
    [DataRow("duplicate", "基包路径和哈希重复")]
    [DataRow("recursive", "XSD")]
    [DataRow("bad-url", "HTTP 地址必须")]
    [DataRow("sizes", "未压缩文件")]
    [DataRow("authored-updater", "清单级 Sources 只能由")]
    [DataRow("md5", "只支持旧内容哈希 CRC32C/SHA256")]
    [DataRow("no-wire-size", "需要正整数 File@Size")]
    [DataRow("userinfo", "且不含凭据")]
    [DataRow("bt-relative", "绝对地址")]
    [DataRow("long-filename", "需要安全的 FileName")]
    [DataRow("empty-patch-sources", "XSD")]
    [DataRow("missing-patch-size", "XSD")]
    [DataRow("missing-patch-sha", "XSD")]
    [DataRow("per-mirror-sha", "XSD")]
    [DataRow("bad-later-mirror", "绝对地址")]
    public void Build_RejectsInvalidPatchAndClearsOutput(string mutation, string error)
    {
        using var workspace = new Workspace();
        workspace.AddPatch(file =>
        {
            var sources = file.Element("Sources")!;
            var delta = sources.Elements("Source").Last();
            var basis = delta.Element("Base")!.Element("File")!;
            var patch = delta.Element("Patch")!.Element("File")!;
            switch (mutation)
            {
                case "base-path": basis.Element("RelativePath")!.Value = "/../private"; break;
                case "base-name": basis.Element("FileName")!.Value = "C:\\file.big"; break;
                case "patch-name": patch.Element("FileName")!.Value = "../patch.hdiff"; break;
                case "big-patch": patch.SetAttributeValue("Size", 320); break;
                case "bad-target-hash": file.SetAttributeValue("Sha256", "1234"); break;
                case "bad-base-hash": basis.SetAttributeValue("Sha256", "G" + BaseHash[1..]); break;
                case "bad-patch-hash": patch.SetAttributeValue("Sha256", new string('0', 64)); break;
                case "inconsistent-target-hash":
                    file.Parent!.SetAttributeValue("HashAlgorithm", "SHA256");
                    file.SetAttributeValue("Hash", BaseHash);
                    break;
                case "no-full": sources.Elements("Source").First().Remove(); break;
                case "wrong-case": delta.SetAttributeValue("Algorithm", "hdiffpatch"); break;
                case "duplicate": sources.Add(new XElement(delta)); break;
                case "recursive": patch.Element("Sources")!.Add(new XElement(delta)); break;
                case "bad-url": patch.Element("Sources")!.Element("Source")!.SetAttributeValue("Url", "file:///other"); break;
                case "md5":
                    file.Parent!.SetAttributeValue("HashAlgorithm", "MD5");
                    file.SetAttributeValue("Hash", "0123456789abcdef0123456789abcdef");
                    break;
                case "no-wire-size": file.Attribute("Size")!.Remove(); break;
                case "userinfo":
                    patch.Element("Sources")!.Element("Source")!.SetAttributeValue("Url", "https://user@example.invalid/file");
                    break;
                case "bt-relative":
                    patch.Element("Sources")!.Element("Source")!.SetAttributeValue("Type", "BT");
                    patch.Element("Sources")!.Element("Source")!.SetAttributeValue("Url", "mods/test.torrent");
                    break;
                case "long-filename": patch.Element("FileName")!.Value = new string('x', 256); break;
                case "empty-patch-sources": patch.Element("Sources")!.RemoveNodes(); break;
                case "missing-patch-size": patch.Attribute("Size")!.Remove(); break;
                case "missing-patch-sha": patch.Attribute("Sha256")!.Remove(); break;
                case "per-mirror-sha":
                    var independent = Mirror("BT", "patch", 1);
                    independent.SetAttributeValue("Sha256", BaseHash);
                    patch.Element("Sources")!.Add(independent);
                    break;
                case "bad-later-mirror":
                    patch.Element("Sources")!.Add(new XElement("Source",
                        new XAttribute("Type", "BT"), new XAttribute("Url", "patch/duplicate.torrent")));
                    break;
                case "sizes":
                    file.Attribute("Compression")!.Remove();
                    file.Attribute("DownloadName")!.Remove();
                    break;
                case "authored-updater":
                    file.Parent!.Add(new XElement("Sources", new XElement("Source", new XAttribute("Type", "UPDATER"),
                        new XAttribute("Version", "2.0"), new XAttribute("Source", "updates/manifest.xml")),
                        new XElement("Source", new XAttribute("Type", "FULL"))));
                    break;
                default: Assert.Fail("mutation not handled"); break;
            }
        });

        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage($"*{error}*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("base", "con.big")]
    [DataRow("base", "nul.big")]
    [DataRow("base", "COM9")]
    [DataRow("base", "COM¹.big")]
    [DataRow("base", "Lpt²")]
    [DataRow("base", "old.big.")]
    [DataRow("base", "old.big ")]
    [DataRow("base-path", "/data/PRN/packs")]
    [DataRow("base-path", "/data//packs")]
    [DataRow("base-path", "/data/LPT3.txt")]
    [DataRow("base-path", "/data/Aux")]
    [DataRow("patch", "CONOUT$.hdiff")]
    [DataRow("target", "CONIN$.big")]
    public void Build_RejectsWindowsUnsafePatchPathsEvenOnOtherOperatingSystems(string field, string value)
    {
        using var workspace = new Workspace();
        workspace.AddPatch(file =>
        {
            var delta = file.Element("Sources")!.Elements("Source").Last();
            var basis = delta.Element("Base")!.Element("File")!;
            var patch = delta.Element("Patch")!.Element("File")!;
            var target = field switch
            {
                "base" => basis.Element("FileName"),
                "base-path" => basis.Element("RelativePath"),
                "patch" => patch.Element("FileName"),
                "target" => file.Element("FileName"),
                _ => throw new ArgumentOutOfRangeException(nameof(field))
            };
            target!.Value = value;
        });
        var build = () => MetadataBuilder.Build(workspace.Source, workspace.Output);
        build.Should().Throw<InvalidOperationException>().WithMessage("*安全的*");
        Directory.Exists(workspace.Output).Should().BeFalse();
    }

    private sealed class Workspace : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory("mod-patch-tests-").FullName;
        internal string Source => Path.Combine(_path, "source");
        internal string Output => Path.Combine(_path, "output");
        private string Leaf => Path.Combine(Source, "mod-v2.xml");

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
            File.WriteAllText(Leaf, """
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

        internal void AddPatch(Action<XElement>? mutate = null)
        {
            var doc = XDocument.Load(Leaf);
            var file = doc.Root!.Element("Manifest")!.Element("File")!;
            file.SetAttributeValue("Sha256", TargetHash);
            file.SetAttributeValue("InstalledSize", 500);
            file.Element("Sources")!.Add(XElement.Parse($"""
                <Source Type="PATCH" Algorithm="HDiffPatch">
                  <Base><File Sha256="{BaseHash}" Size="450"><FileName>example-v1.big</FileName><RelativePath>/</RelativePath></File></Base>
                  <Patch><File Sha256="{PatchHash}" Size="6">
                    <FileName>example.hdiff</FileName>
                    <Sources><Source Type="HTTP" Url="https://example.invalid/example.hdiff"/></Sources>
                  </File></Patch>
                </Source>
                """));
            mutate?.Invoke(file);
            doc.Save(Leaf);
        }

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
