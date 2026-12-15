using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace Ra3.BattleNet.Metadata;

/// <summary>从作者的独立补丁索引生成与已发布普通清单精确绑定的 v1 索引。</summary>
internal static class ModPatchCatalogPublisher
{
    internal const string FileName = "mod-patches.v1.xml";

    internal static void Publish(string inputPath, MetadataReadResult published, string outputDir)
    {
        if (!File.Exists(inputPath))
            return;

        using var reader = XmlReader.Create(inputPath, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 4 * 1024 * 1024,
        });
        var input = XDocument.Load(reader, LoadOptions.SetLineInfo).Root!;
        Check(input, "ModPatchCatalog", ["Version"], ["Package"]);
        if (Attr(input, "Version") != "1" || !input.Elements().Any())
            throw Error(input, "需要 Version=\"1\" 和至少一个 Package");

        var packages = new HashSet<(string Mod, string Version)>();
        var result = new XElement("ModPatchCatalog", new XAttribute("Version", "1"));
        foreach (var node in input.Elements())
        {
            Check(node, "Package", ["ModId", "Version"], ["Patch"]);
            var modId = Attr(node, "ModId");
            var version = Attr(node, "Version");
            var mod = published.Root.Catalog().Mod(modId)
                ?? throw Error(node, $"没有发布模组 {modId}");
            if (!packages.Add((mod.Id, version)) || !node.Elements().Any())
                throw Error(node, $"{mod.Id} {version} 重复或没有 Patch");

            var package = mod.Package(version) ?? throw Error(node, $"没有发布版本 {mod.Id} {version}");
            var id = package.ManifestId ?? throw Error(node, "版本没有登记普通清单");
            var source = MetadataResourceUri.Resolve(published.EntryPath, mod.ManifestSource(version));
            if (!source.IsFile || source.IsUnc || source.Query.Length != 0 || source.Fragment.Length != 0)
                throw Error(node, "普通清单必须位于本次发布目录内");
            var relative = Path.GetRelativePath(outputDir, source.LocalPath);
            if (Path.IsPathRooted(relative) || relative == ".."
                || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                throw Error(node, "普通清单必须位于本次发布目录内");

            var manifest = MetadataSourceManifest.Resolve(published, package.Raw)?.ToManifestEntry()
                ?? throw Error(node, $"无法读取普通清单 {id}");
            using var leaf = File.OpenRead(source.LocalPath);
            var output = new XElement("Package",
                new XAttribute("ModId", mod.Id), new XAttribute("Version", version),
                new XAttribute("ManifestId", id), new XAttribute("ManifestSha256", Convert.ToHexString(SHA256.HashData(leaf))));
            var entries = new HashSet<(string Path, string Name, string BaseHash)>();
            foreach (var patch in node.Elements())
                output.Add(BuildPatch(patch, manifest, entries));
            result.Add(output);
        }

        var outputPath = Path.Combine(outputDir, FileName);
        using var file = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        new XDocument(result).Save(file);
    }

    private static XElement BuildPatch(XElement node, ManifestEntry manifest,
        HashSet<(string Path, string Name, string BaseHash)> entries)
    {
        Check(node, "Patch", ["RelativePath", "FileName", "Algorithm"], ["Base", "Artifact", "Target"]);
        var rawPath = Attr(node, "RelativePath");
        var path = NormalizePath(rawPath);
        var name = Attr(node, "FileName");
        if (rawPath != path || !SafeSegment(name) || (path != "/" && path[1..].Split('/').Any(p => !SafeSegment(p))))
            throw Error(node, "目标路径必须是普通相对路径");
        if (Attr(node, "Algorithm") != "hdiffpatch")
            throw Error(node, "v1 只支持 hdiffpatch");

        var matches = manifest.Files.Where(f => string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(NormalizePath(f.RelativePath), path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1)
            throw Error(node, $"普通清单必须恰好有一个匹配文件：{path} {name}");
        var targetFile = matches[0];
        if (manifest.HashAlgorithm is not ("CRC32C" or "MD5" or "SHA256")
            || string.IsNullOrWhiteSpace(targetFile.Hash) || targetFile.Compression == "zip"
            || !targetFile.Sources.Any(s => s.Type is "HTTP" or "BT"))
            throw Error(node, "目标必须有内容哈希，并保留原有 HTTP/BT 单文件完整下载");

        var basis = Fingerprint(Child(node, "Base"));
        var artifactNode = Child(node, "Artifact");
        var artifact = Fingerprint(artifactNode, hasSources: true);
        var target = Fingerprint(Child(node, "Target"), allowEmpty: true);
        if (!entries.Add((path.ToUpperInvariant(), name.ToUpperInvariant(), basis.Hash)))
            throw Error(node, "同一目标与基包 SHA-256 重复");
        if (manifest.HashAlgorithm == "SHA256" && !string.Equals(target.Hash, targetFile.Hash, StringComparison.OrdinalIgnoreCase))
            throw Error(node, "Target SHA-256 与普通清单内容哈希不符");
        if (targetFile.Size is long fullSize && (artifact.Size >= fullSize
            || (targetFile.Compression is null && target.Size != fullSize)))
            throw Error(node, "补丁必须小于完整下载；未压缩目标的大小必须与普通清单一致");

        var sources = artifactNode.Elements().Select(Source).ToList();
        if (sources.Count == 0)
            throw Error(artifactNode, "至少需要一个补丁下载来源");
        if (sources.Select(s => ((string?)s.Attribute("Type"), (string?)s.Attribute("Url"))).Distinct().Count() != sources.Count)
            throw Error(artifactNode, "补丁下载来源重复");

        var artifactOutput = Write("Artifact", artifact);
        artifactOutput.Add(sources);
        return new XElement("Patch", new XAttribute("RelativePath", NormalizePath(targetFile.RelativePath)),
            new XAttribute("FileName", targetFile.FileName), new XAttribute("Algorithm", "hdiffpatch"),
            new XAttribute("LegacyHashAlgorithm", manifest.HashAlgorithm), new XAttribute("LegacyHash", targetFile.Hash),
            Write("Base", basis), artifactOutput, Write("Target", target));
    }

    private static XElement Source(XElement node)
    {
        Check(node, "Source", ["Type", "Url"], []);
        var type = Attr(node, "Type");
        var url = Attr(node, "Url");
        if (type is not ("HTTP" or "BT") || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0
            || (type == "BT" && !uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)))
            throw Error(node, "下载来源必须是 HTTP(S)，BT 路径须以 .torrent 结尾");
        return new XElement("Source", new XAttribute("Type", type), new XAttribute("Url", url));
    }

    private static (string Hash, long Size) Fingerprint(XElement node, bool hasSources = false, bool allowEmpty = false)
    {
        Check(node, node.Name.LocalName, ["Sha256", "Size"], hasSources ? ["Source"] : []);
        var sha = Attr(node, "Sha256");
        var sizeText = Attr(node, "Size");
        if (sha.Length != 64 || !sha.All(char.IsAsciiHexDigit)
            || !long.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var size)
            || size < (allowEmpty ? 0 : 1))
            throw Error(node, "要求 64 位十六进制 SHA-256 和有效字节数");
        return (sha.ToUpperInvariant(), size);
    }

    private static XElement Write(string name, (string Hash, long Size) value)
        => new(name, new XAttribute("Sha256", value.Hash), new XAttribute("Size", value.Size));

    private static XElement Child(XElement parent, string name)
    {
        var nodes = parent.Elements(name).ToList();
        return nodes.Count == 1 ? nodes[0] : throw Error(parent, $"必须恰好有一个 {name}");
    }

    private static string Attr(XElement node, string name)
    {
        var value = (string?)node.Attribute(name);
        return !string.IsNullOrWhiteSpace(value) && value == value.Trim()
            ? value : throw Error(node, $"缺少有效属性 {name}");
    }

    private static void Check(XElement node, string name, string[] attributes, string[] children)
    {
        if (node.Name != name || node.Attributes().Any(a => a.Name.Namespace != XNamespace.None
                || a.IsNamespaceDeclaration || !attributes.Contains(a.Name.LocalName))
            || node.Elements().Any(e => e.Name.Namespace != XNamespace.None || !children.Contains(e.Name.LocalName))
            || node.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
            throw Error(node, $"{name} 含不支持的属性或内容");
    }

    private static string NormalizePath(string value)
        => "/" + value.Replace('\\', '/').Trim('/');

    private static bool SafeSegment(string segment)
        => segment.Length != 0 && segment is not ("." or "..") && segment == segment.Trim() && !segment.EndsWith('.')
            && !segment.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c));

    private static InvalidOperationException Error(XElement node, string reason)
        => new($"{FileName}:{((IXmlLineInfo)node).LineNumber} <{node.Name}>：{reason}");
}
