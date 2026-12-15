using System.Globalization;
using System.Xml.Linq;

namespace Ra3.BattleNet.Metadata;

/// <summary>Validates the meaning of optional file-level PATCH sources; XSD validates their structure.</summary>
internal static class ManifestPatchValidator
{
    internal static void Validate(XElement target, IReadOnlyList<XElement> sources, string oldHash,
        string oldAlgorithm, string where, List<string> errors)
    {
        var deltas = sources.Where(source => (string?)source.Attribute("Type") == "PATCH").ToArray();
        if (deltas.Length == 0 && target.Attribute("Sha256") is null && target.Attribute("InstalledSize") is null)
            return;

        var targetSha = (string?)target.Attribute("Sha256");
        var hasInstalledSize = ReadSize(target, "InstalledSize", out var installedSize);
        if (!ValidSha(targetSha) || !hasInstalledSize)
            errors.Add($"{where}: PATCH 目标需要外层 File@Sha256 和正整数 File@InstalledSize");
        if (oldAlgorithm == "SHA256" && !string.Equals(oldHash, targetSha, StringComparison.OrdinalIgnoreCase))
            errors.Add($"{where}: File@Sha256 与旧 File@Hash 不一致");
        var hasFullSize = ReadSize(target, "Size", out var fullSize);
        if (target.Attribute("Compression") is null && hasFullSize && hasInstalledSize && fullSize != installedSize)
            errors.Add($"{where}: 未压缩文件的 File@Size 与 File@InstalledSize 必须一致");
        if (deltas.Length == 0)
            return;
        if (oldAlgorithm is not ("CRC32C" or "SHA256") || (string?)target.Attribute("Compression") == "zip")
            errors.Add($"{where}: PATCH 只支持旧内容哈希 CRC32C/SHA256 的单文件（不支持 ZIP 目录产物）");
        if (!hasFullSize)
            errors.Add($"{where}: PATCH 需要正整数 File@Size 来比较完整下载物大小");
        if (!SafeSegment((string?)target.Element("FileName")) || !TryRelative((string?)target.Element("RelativePath"), out _))
            errors.Add($"{where}: PATCH 目标必须是安全的托管相对路径和文件名");

        var seen = new HashSet<(string Path, string Name, string Sha)>();
        foreach (var delta in deltas)
        {
            if ((string?)delta.Attribute("Algorithm") != "HDiffPatch" || delta.Attribute("Url") != null)
                errors.Add($"{where}: PATCH 必须使用 Algorithm=\"HDiffPatch\"，下载地址只能写在 Patch/File/Sources");

            var basis = delta.Element("Base")?.Element("File");
            var baseSha = (string?)basis?.Attribute("Sha256");
            var baseName = (string?)basis?.Element("FileName");
            if (basis is null || !ValidSha(baseSha) || !ReadSize(basis, "Size", out _)
                || !SafeSegment(baseName) || !TryRelative((string?)basis.Element("RelativePath"), out var path))
            {
                errors.Add($"{where}: PATCH Base/File 需要安全的 FileName 和 RelativePath、SHA-256 及正整数 Size");
            }
            else if (!seen.Add((path.ToUpperInvariant(), baseName!.ToUpperInvariant(), baseSha!.ToUpperInvariant())))
            {
                errors.Add($"{where}: PATCH 基包路径和哈希重复");
            }

            var patch = delta.Element("Patch")?.Element("File");
            if (patch is null || !ValidSha((string?)patch.Attribute("Sha256"))
                || !SafeSegment((string?)patch.Element("FileName")) || !ReadSize(patch, "Size", out var patchSize))
            {
                errors.Add($"{where}: PATCH Patch/File 需要安全的 FileName、SHA-256 及正整数 Size");
                continue;
            }
            if (hasFullSize && patchSize >= fullSize)
                errors.Add($"{where}: PATCH 必须小于完整下载物");
            foreach (var source in patch.Element("Sources")!.Elements("Source"))
                ValidateDownloadSource(source, $"{where} PATCH", errors, patchDownload: true);
        }
    }

    internal static void ValidateDownloadSource(XElement source, string where, List<string> errors, bool patchDownload = false)
    {
        if (source.HasElements || source.Attribute("Algorithm") != null)
            errors.Add($"{where}: HTTP/BT Source 不能含 PATCH 属性或子节点");

        var type = (string?)source.Attribute("Type");
        var url = (string?)source.Attribute("Url");
        if (patchDownload && !IsHttp(url, rejectUserInfo: true))
        {
            errors.Add($"{where}: 补丁 {type} 地址必须是 http/https 绝对地址，且不含凭据");
            return;
        }
        switch (type)
        {
            case "BT":
                if (url is null || !url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                    errors.Add($"{where}: BT 地址必须以 .torrent 结尾: {url}");
                break;
            case "HTTP":
                if (!IsHttp(url))
                    errors.Add($"{where}: HTTP 地址必须是 http/https 绝对地址: {url}");
                break;
            default:
                errors.Add($"{where}: Source Type 非法: {type}");
                break;
        }
    }

    private static bool IsHttp(string? url, bool rejectUserInfo = false)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && (!rejectUserInfo || uri.UserInfo.Length == 0);

    private static bool ValidSha(string? value) => value is { Length: 64 }
        && value.All(char.IsAsciiHexDigit)
        && value.Any(c => char.ToUpperInvariant(c) != char.ToUpperInvariant(value[0]));

    private static bool ReadSize(XElement node, string attribute, out long size)
        => long.TryParse((string?)node.Attribute(attribute), NumberStyles.None, CultureInfo.InvariantCulture, out size) && size > 0;

    private static bool TryRelative(string? value, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (value == "/")
            return true;
        path = value.StartsWith('/') ? value[1..] : value;
        return path.Split('/').All(SafeSegment);
    }

    // Use explicit Windows filename rules even when the metadata build runs on Linux.
    private static bool SafeSegment(string? value) => value is { Length: > 0 and <= 255 }
        && value == value.Trim() && value is not "." and not ".." && !value.EndsWith('.')
        && !value.Any(c => char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
        && !ReservedWindowsName(value.Split('.', 2)[0]);

    private static bool ReservedWindowsName(string stem)
        => stem.ToUpperInvariant() is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$"
        || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                              || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                            && "123456789¹²³".Contains(stem[3]);
}
