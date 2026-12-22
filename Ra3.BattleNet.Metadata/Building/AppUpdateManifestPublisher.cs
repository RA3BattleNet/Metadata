using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Ra3.BattleNet.Metadata;

/// <summary>Projects the active UpdateKind onto the existing App leaf, preserving legacy lookup.</summary>
internal static class AppUpdateManifestPublisher
{
    private const string PublishAttribute = "PublishInManifest";
    private const string OrderAttribute = "SourceOrder";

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
            foreach (var attribute in updates.Attributes()
                         .Where(a => a.Name == PublishAttribute || a.Name == OrderAttribute).ToArray())
            {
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

        ValidateFull(manifest, manifestId, id);
        var full = new XElement("Source", new XAttribute("Type", "FULL"));
        manifest.Add((string?)kind.Attribute(OrderAttribute) switch
        {
            null or "UPDATER FULL" => new XElement("Sources", projected, full),
            "FULL UPDATER" => new XElement("Sources", full, projected),
            _ => throw Invalid($"清单 '{manifestId}' 的 {OrderAttribute} 无效"),
        });
        leaf.Save(path);
        SchemaValidator.EnsureValid(path, leafSchema, "发布应用清单");
    }

    // FULL 只引用原 File 表。不能把缺少有效完整下载或下载物彼此覆盖的清单标记为可用。
    private static void ValidateFull(XElement manifest, string manifestId, string? appId)
    {
        var files = manifest.Elements("File").ToArray();
        var algorithm = (string?)manifest.Attribute("HashAlgorithm");
        if (files.Length == 0 || algorithm is not (null or "CRC32C" or "SHA256"))
            throw Invalid($"清单 '{manifestId}' 的 FULL 需要含 CRC32C 或 SHA256 的完整文件");
        if (string.Equals(appId, "content", StringComparison.OrdinalIgnoreCase))
        {
            if (files.Any(file => !InstallName(file).EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
                throw Invalid($"清单 '{manifestId}' 的 FULL 内容完整包的每个文件都应解压为 ZIP");
        }
        else if (files.Count(file => InstallName(file).EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) != 1)
        {
            throw Invalid($"清单 '{manifestId}' 的 FULL 桌面安装包必须恰好包含一个安装器");
        }

        var hashLength = algorithm == "SHA256" ? 64 : 8;
        var downloads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(Path.GetTempPath(), "ra3-metadata-full-output");
        var rootPrefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var file in files)
        {
            var installName = InstallName(file);
            var downloadName = (string?)file.Attribute("DownloadName") ?? installName;
            if (!IsFileName(installName))
                throw Invalid($"清单 '{manifestId}' 的 FULL 安装文件名无效：{installName}");
            if (!IsFileName(downloadName) || !downloads.Add(downloadName))
                throw Invalid($"清单 '{manifestId}' 的 FULL 下载文件名无效或重复：{downloadName}");
            var relativePath = (string?)file.Element("RelativePath") ?? string.Empty;
            var output = OutputPath(root, rootPrefix, relativePath, installName);
            if (output is null || !outputs.Add(output))
                throw Invalid($"清单 '{manifestId}' 的 FULL 安装输出路径越出目录或重复：{relativePath}/{installName}");
            var hash = (string?)file.Attribute("Hash");
            if (!long.TryParse((string?)file.Attribute("Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) || size <= 0
                || hash is null || hash.Length != hashLength || !hash.All(char.IsAsciiHexDigit)
                || (string?)file.Attribute("Compression") is not (null or "zstd"))
                throw Invalid($"清单 '{manifestId}' 的 FULL 文件缺少有效的大小、哈希或压缩方式：{installName}");
            var mirrors = file.Elements("Sources").Elements("Source").ToArray();
            if (mirrors.Length == 0 || mirrors.Any(s =>
            {
                var type = (string?)s.Attribute("Type");
                var url = (string?)s.Attribute("Url");
                return type is not ("HTTP" or "BT")
                    || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsHttp(uri)
                    || type == "BT" && !url!.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);
            }))
                throw Invalid($"清单 '{manifestId}' 的 FULL 需要每个 File 含无凭据的 HTTP/BT 来源，BT 地址必须以 .torrent 结尾");
        }
    }

    private static string InstallName(XElement file) => (string?)file.Element("FileName") ?? string.Empty;

    private static bool IsFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..")
        && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0;

    private static string? OutputPath(string root, string rootPrefix, string relativePath, string fileName)
    {
        try
        {
            var relative = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)
                .Trim(Path.DirectorySeparatorChar);
            var output = Path.GetFullPath(Path.Combine(root, relative, fileName));
            return output.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) ? output : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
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
