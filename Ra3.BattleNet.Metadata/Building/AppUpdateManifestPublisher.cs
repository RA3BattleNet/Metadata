using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace Ra3.BattleNet.Metadata;

/// <summary>从旧发布物生成供新客户端单独读取的应用清单，不改写旧发布物。</summary>
internal static class AppUpdateManifestPublisher
{
    internal const string FileName = "app-update-manifests.v1.xml";

    internal static void Publish(string selectorPath, MetadataReadResult published, string outputDir)
    {
        if (!File.Exists(selectorPath))
            return;

        var selection = LoadXml(File.OpenRead(selectorPath)).Root!;
        if (selection.Name != "AppUpdateManifestSelection" ||
            (string?)selection.Attribute("Version") != "1" ||
            selection.Attributes().Any(a => a.Name != "Version") ||
            selection.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
            throw Invalid("入口必须是 AppUpdateManifestSelection Version=\"1\"");

        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selection.Elements())
        {
            var id = (string?)item.Attribute("ID");
            if (item.Name != "Application" || string.IsNullOrWhiteSpace(id) || id != id.Trim() ||
                item.Attributes().Any(a => a.Name != "ID") || !string.IsNullOrWhiteSpace(item.Value) ||
                item.HasElements || !selected.Add(id))
                throw Invalid("Application 必须有唯一的 ID，且不能有其他属性或子节点");
        }

        if (selected.Count == 0)
            throw Invalid("必须至少选择一个 Application；不发布时无需放置该文件");

        var legacy = published.Document.Root!;
        var projected = new XElement("AppUpdateManifests", new XAttribute("Version", 1));
        foreach (var id in selected.Order(StringComparer.Ordinal))
            projected.Add(Project(legacy, outputDir, published.EntryPath, id));

        // 这是单独声明的新地址；若已有同名资源，宁可失败也不覆盖。
        using var output = new FileStream(Path.Combine(outputDir, FileName), FileMode.CreateNew, FileAccess.Write);
        new XDocument(projected).Save(output);
    }

    private static XElement Project(XElement legacy, string outputDir, string metadataPath, string id)
    {
        var app = ExactlyOne(legacy.Elements("Application").Where(e => (string?)e.Attribute("ID") == id),
            $"找不到唯一的 Application '{id}'");
        // Desktop 旧版取第一个直接子节点，不可在新格式里改选另一条线。
        var kind = app.Elements("UpdateKind").FirstOrDefault()
            ?? throw Invalid($"Application '{id}' 缺少 UpdateKind");
        var version = (string?)kind.Attribute("Current");
        if (string.IsNullOrWhiteSpace(version))
            throw Invalid($"Application '{id}' 的 UpdateKind 缺少 Current");
        var updater = ExactlyOne(kind.Elements("Updater").Where(e => (string?)e.Attribute("Version") == version),
            $"Application '{id}' 找不到唯一的 Updater '{version}'");
        if (string.IsNullOrWhiteSpace((string?)updater.Attribute("Source")))
            throw Invalid($"Application '{id}' 的 Updater '{version}' 缺少 Source");

        var package = ExactlyOne(app.Elements("Packages").Elements("Package").Where(e => (string?)e.Attribute("Version") == version),
            $"Application '{id}' 找不到唯一的完整包 '{version}'");
        var manifestId = (string?)package.Element("Manifest");
        if (string.IsNullOrWhiteSpace(manifestId))
            throw Invalid($"Application '{id}' 的版本 '{version}' 缺少 Manifest");
        var stub = ExactlyOne(legacy.Elements("Manifest").Where(e => (string?)e.Attribute("ID") == manifestId),
            $"找不到唯一的清单登记 '{manifestId}'");
        var source = (string?)stub.Attribute("Source");
        if (string.IsNullOrWhiteSpace(source))
            throw Invalid($"清单 '{manifestId}' 必须有独立的发布文件");

        var leafUri = MetadataResourceUri.Resolve(metadataPath, source);
        if (!leafUri.IsFile || leafUri.IsUnc || leafUri.Query.Length > 0 || leafUri.Fragment.Length > 0)
            throw Invalid($"清单 '{manifestId}' 不是本次构建中的文件");
        var path = leafUri.LocalPath;
        var relative = Path.GetRelativePath(outputDir, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            throw Invalid($"清单 '{manifestId}' 不得指向发布目录之外");

        var bytes = File.ReadAllBytes(path);
        var leaf = LoadXml(new MemoryStream(bytes, writable: false));
        var manifest = ExactlyOne(leaf.Root!.Elements("Manifest").Where(e => (string?)e.Attribute("ID") == manifestId),
            $"发布清单中找不到唯一的正文 '{manifestId}'");
        if (manifest.Element("UpdateKind") != null || manifest.Attribute("Source") != null)
            throw Invalid($"发布清单 '{manifestId}' 不是旧版完整包正文");

        var combined = new XElement(manifest);
        combined.Add(new XElement(kind));
        return new XElement("Application",
            new XAttribute("ID", id),
            new XAttribute("Version", version),
            new XAttribute("LegacyManifestSha256", Convert.ToHexString(SHA256.HashData(bytes))),
            combined);
    }

    private static XElement ExactlyOne(IEnumerable<XElement> matches, string message)
    {
        using var iterator = matches.GetEnumerator();
        if (!iterator.MoveNext())
            throw Invalid(message);
        var result = iterator.Current;
        if (iterator.MoveNext())
            throw Invalid(message);
        return result;
    }

    private static XDocument LoadXml(Stream input)
    {
        using (input)
        using (var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        }))
            return XDocument.Load(reader);
    }

    private static InvalidOperationException Invalid(string message) => new($"{FileName}：{message}");
}
