using System.Xml;
using System.Xml.Linq;

namespace Ra3.BattleNet.Metadata;

/// <summary>Projects the active UpdateKind onto the existing App leaf, preserving legacy lookup.</summary>
internal static class AppUpdateManifestPublisher
{
    private const string PublishAttribute = "PublishInManifest";

    internal static void Publish(string metadataPath, string outputDir, string leafSchema)
    {
        var published = LoadXml(metadataPath);
        var root = published.Root!;
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var touched = false;
        foreach (var app in root.Elements("Application"))
        {
            var updates = app.Elements("UpdateKind").ToArray();
            var enabled = updates.Where(kind => ((string?)kind.Attribute(PublishAttribute))?.Trim() is "true" or "1").ToArray();
            if (enabled.Length > 0)
            {
                var id = (string?)app.Attribute("ID");
                if (enabled.Length != 1 || enabled[0] != updates[0])
                    throw Invalid($"Application '{id}' 只能在首个 UpdateKind 上启用 {PublishAttribute}");
                Project(root, outputDir, metadataPath, leafSchema, app, enabled[0], claimed);
            }
            foreach (var kind in updates)
            {
                if (kind.Attribute(PublishAttribute) is not { } attribute)
                    continue;
                attribute.Remove();
                touched = true;
            }
        }
        if (touched)
            published.Save(metadataPath);
    }

    private static void Project(XElement root, string outputDir, string metadataPath, string leafSchema,
        XElement app, XElement kind, HashSet<string> claimed)
    {
        var id = (string?)app.Attribute("ID");
        var version = (string?)kind.Attribute("Current");
        if (string.IsNullOrWhiteSpace(version))
            throw Invalid($"Application '{id}' 的 UpdateKind 缺少 Current");
        var updater = ExactlyOne(kind.Elements("Updater").Where(e => (string?)e.Attribute("Version") == version),
            $"Application '{id}' 找不到唯一的 Updater '{version}'");
        var updaterSource = (string?)updater.Attribute("Source");
        if (string.IsNullOrWhiteSpace(updaterSource))
            throw Invalid($"Application '{id}' 的 Updater '{version}' 缺少 Source");
        ValidateEndpoint(updaterSource, kind, id);

        var package = ExactlyOne(app.Elements("Packages").Elements("Package").Where(e => (string?)e.Attribute("Version") == version),
            $"Application '{id}' 找不到唯一的完整包 '{version}'");
        var manifestId = (string?)package.Element("Manifest");
        if (string.IsNullOrWhiteSpace(manifestId) || !claimed.Add(manifestId))
            throw Invalid($"Application '{id}' 的版本 '{version}' 没有唯一的 Manifest");
        if (root.Elements().Where(entity => (entity.Name.LocalName is "Mod" or "Application") && entity != app)
            .Elements("Packages").Elements("Package").Elements("Manifest")
            .Any(reference => string.Equals(reference.Value, manifestId, StringComparison.OrdinalIgnoreCase)))
            throw Invalid($"App 清单 '{manifestId}' 不能与其他应用或模组共享更新来源");
        var stub = ExactlyOne(root.Elements("Manifest").Where(e => (string?)e.Attribute("ID") == manifestId),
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

        var leaf = LoadXml(path);
        var manifest = ExactlyOne(leaf.Root!.Elements("Manifest").Where(e => (string?)e.Attribute("ID") == manifestId),
            $"发布清单中找不到唯一的正文 '{manifestId}'");
        if (manifest.Element("Sources") != null || manifest.Attribute("Source") != null)
            throw Invalid($"发布清单 '{manifestId}' 不是原完整包正文，或已经声明了更新来源");

        // 不重写 Source：它仍以原 metadata.xml 的来源为基准，不能按叶子地址重新解析。
        var projected = new XElement("Source", new XAttribute("Type", "UPDATER"), updater.Attributes());
        foreach (var name in new[] { "BaseUrl", "FallbackBaseUrl", "DisplayName" })
            projected.SetAttributeValue(name, (string?)kind.Attribute(name));
        manifest.Add(new XElement("Sources", projected));
        leaf.Save(path);
        SchemaValidator.EnsureValid(path, leafSchema, "发布应用清单");
    }

    private static void ValidateEndpoint(string source, XElement kind, string? id)
    {
        // Check the same resolution policy as Desktop without committing to a production host.
        try
        {
            if (!IsHttp(MetadataResourceUri.Resolve("https://metadata.example.invalid/metadata.xml", source)))
                throw Invalid($"Application '{id}' 的 UPDATER Source 必须解析为不含凭据的 HTTP(S) 地址");
        }
        catch (UriFormatException)
        {
            throw Invalid($"Application '{id}' 的 UPDATER Source 不是有效地址");
        }

        foreach (var name in new[] { "BaseUrl", "FallbackBaseUrl" })
        {
            var value = ((string?)kind.Attribute(name))?.Trim();
            if (!string.IsNullOrEmpty(value)
                && (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !IsHttp(uri)))
                throw Invalid($"Application '{id}' 的 UPDATER {name} 必须是无凭据的 HTTP(S) 绝对地址");
        }
    }

    private static bool IsHttp(Uri uri) => uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0;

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

    private static XDocument LoadXml(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        return XDocument.Load(reader);
    }

    private static InvalidOperationException Invalid(string message) => new($"应用清单 UPDATER：{message}");
}
