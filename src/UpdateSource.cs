using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;

namespace DeskNotes
{
    // Only fetch the fixed repository's release metadata and Windows archive.
    // Staged files are never executed here.
    internal static class UpdateSource
    {
        private const string Latest = "https://api.github.com/repos/demon8288/DeskMemo/releases/latest";
        private const string Releases = "https://github.com/demon8288/DeskMemo/releases/";
        private const string Binary = AppInfo.Executable;
        private const string Guide = AppInfo.Manual;
        private const int MaxArchive = 16 * 1024 * 1024;
        private const int MaxMetadata = 1024 * 1024;

        [DataContract]
        private sealed class Release
        {
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Preview { get; set; }
            [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
            [DataMember(Name = "html_url", IsRequired = true)] public string Page { get; set; }
            [DataMember(Name = "assets", IsRequired = true)] public Asset[] Assets { get; set; }
        }

        [DataContract]
        private sealed class Asset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "browser_download_url")] public string Url { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
        }

        internal static Version Fetch(Version current, string targetDirectory, Action<string> progress,
            CancellationToken cancellation, Action<string, string> verifiedHashes = null)
        {
            return Fetch(current, targetDirectory, progress, cancellation,
                new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, verifiedHashes);
        }

        internal static Version Fetch(Version current, string targetDirectory, Action<string> progress,
            CancellationToken cancellation, HttpMessageHandler handler, Action<string, string> verifiedHashes = null)
        {
            using (var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("DeskMemo/" + current.ToString(3));
                cancellation.ThrowIfCancellationRequested();
                progress("正在检查更新…");
                var json = Download(client, Latest, MaxMetadata, false, cancellation);
                Asset asset;
                var version = ReadRelease(json, out asset);
                cancellation.ThrowIfCancellationRequested();
                if (version <= current) return null;

                progress("发现新版本 v" + version + "，正在下载更新包…");
                var archive = Download(client, asset.Url, (int)asset.Size, true, cancellation);
                cancellation.ThrowIfCancellationRequested();
                progress("正在校验更新包…");
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(archive)).Replace("-", "");
                    if (archive.Length != asset.Size ||
                        !string.Equals("sha256:" + hash, asset.Digest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("更新包校验失败，请稍后重试。");
                }
                try
                {
                    Extract(archive, targetDirectory, version, cancellation, verifiedHashes);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
                    ex is UnauthorizedAccessException || ex is BadImageFormatException ||
                    ex is NotSupportedException || ex is ArgumentException ||
                    ex is System.ComponentModel.Win32Exception)
                {
                    throw new InvalidDataException("更新包无效或无法写入临时目录，请检查后重试。", ex);
                }
                cancellation.ThrowIfCancellationRequested();
                return version;
            }
        }

        private static Version ReadRelease(byte[] json, out Asset asset)
        {
            Release release;
            try
            {
                using (var input = new MemoryStream(json, false))
                    release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(input);
            }
            catch (Exception ex) when (ex is SerializationException || ex is System.Xml.XmlException ||
                ex is FormatException || ex is OverflowException)
            {
                throw new InvalidDataException("无法识别发布信息，请稍后重试。", ex);
            }
            Version version;
            if (release == null || release.Draft || release.Preview ||
                string.IsNullOrEmpty(release.Tag) || !Version.TryParse(release.Tag.Substring(1), out version) ||
                version.Build < 0 || version.Revision >= 0 || release.Tag != "v" + version ||
                release.Page != Releases + "tag/" + release.Tag)
                throw new InvalidDataException("未取得有效的正式版本信息，请稍后重试。");
            string name = "DeskMemo-" + release.Tag + "-Windows.zip";
            var files = release.Assets?.Where(a => a != null && a.Name == name).ToArray();
            asset = files != null && files.Length == 1 ? files[0] : null;
            if (asset == null || asset.State != "uploaded" ||
                asset.Url != Releases + "download/" + release.Tag + "/" + name ||
                asset.Size <= 0 || asset.Size > MaxArchive || asset.Digest == null ||
                asset.Digest.Length != 71 || !asset.Digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !asset.Digest.Skip(7).All(Uri.IsHexDigit))
                throw new InvalidDataException("未找到可验证的 Windows 便携版更新包，请稍后重试。");
            return version;
        }

        private static byte[] Download(HttpClient client, string url, int limit, bool package,
            CancellationToken cancellation)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(package ? 90 : 20));
                var token = timeout.Token;
                var uri = new Uri(url);
                try
                {
                    for (int redirects = 0; ; redirects++)
                    {
                        using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                        {
                            request.Headers.Accept.ParseAdd(package ? "application/octet-stream" : "application/vnd.github+json");
                            using (var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                                .GetAwaiter().GetResult())
                            {
                                int status = (int)response.StatusCode;
                                if (package && redirects < 3 && (status == 301 || status == 302 ||
                                    status == 303 || status == 307 || status == 308))
                                {
                                    uri = response.Headers.Location;
                                    if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
                                        !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                                        (uri.Host != "release-assets.githubusercontent.com" &&
                                         uri.Host != "objects.githubusercontent.com"))
                                        throw new InvalidDataException("更新包下载地址无法验证。");
                                    continue;
                                }
                                if (status == 403 || status == 429)
                                    throw new InvalidDataException("更新服务暂时限制访问，请稍后重试。");
                                if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
                                    throw new InvalidDataException("更新服务暂不可用（" + status + "），请稍后重试。");
                                long? length = response.Content.Headers.ContentLength;
                                if (length > limit) throw new InvalidDataException("更新文件大小超出限制。");
                                // On .NET Framework the handler timeout stops at the response headers.
                                using (token.Register(response.Dispose))
                                using (var body = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                                using (var output = new MemoryStream())
                                {
                                    CopyLimited(body, output, limit, token);
                                    if (length.HasValue && output.Length != length.Value)
                                        throw new InvalidDataException("下载未完成，请稍后重试。");
                                    return output.ToArray();
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) when (token.IsCancellationRequested || ex is OperationCanceledException ||
                    ex is HttpRequestException || ex is IOException || ex is WebException || ex is FormatException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (token.IsCancellationRequested || ex is OperationCanceledException)
                        throw new TimeoutException("检查或下载更新超时，请稍后重试。", ex);
                    throw new IOException("无法连接更新服务，请检查网络连接后重试。", ex);
                }
            }
        }

        private static void CopyLimited(Stream source, Stream target, long limit, CancellationToken token)
        {
            var buffer = new byte[32768];
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                limit -= count;
                if (limit < 0) throw new InvalidDataException("更新文件大小超出限制。");
                target.Write(buffer, 0, count);
            }
            token.ThrowIfCancellationRequested();
        }

        private static void Extract(byte[] archive, string folder, Version version, CancellationToken token,
            Action<string, string> verifiedHashes)
        {
            if (Directory.EnumerateFileSystemEntries(folder).Any() ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("更新临时目录无效。");
            using (var input = new MemoryStream(archive, false))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            {
                if (zip.Entries.Count != 2 && zip.Entries.Count != 3)
                    throw new InvalidDataException("更新包文件数量不正确。");
                string root = null;
                bool hasFolder = false;
                ZipArchiveEntry exe = null, guide = null;
                foreach (var entry in zip.Entries)
                {
                    string[] parts = entry.FullName.Replace('\\', '/').Split('/');
                    string parent = parts.Length == 1 ? "" : parts[0];
                    string leaf = parts[parts.Length - 1];
                    if (parts.Length > 2 || (root != null && root != parent) ||
                        (parts.Length == 2 && (string.IsNullOrWhiteSpace(parent) || parent.EndsWith(".") ||
                         parent != parent.Trim() || parent.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                         string.Equals(parent, "Data", StringComparison.OrdinalIgnoreCase))))
                        throw new InvalidDataException("更新包目录不正确。");
                    root = parent;
                    if (leaf == "" && parent != "" && !hasFolder && entry.Length == 0) hasFolder = true;
                    else if (leaf == Binary && exe == null) exe = entry;
                    else if (leaf == Guide && guide == null) guide = entry;
                    else throw new InvalidDataException("更新包包含意外的文件。");
                }
                if (exe == null || guide == null) throw new InvalidDataException("更新包不完整。");
                // Never use archive-supplied names to create paths.
                var path = Path.Combine(folder, Binary);
                string exeHash = WriteFile(exe, path, MaxArchive * 2, token);
                string guideHash = WriteFile(guide, Path.Combine(folder, Guide), MaxMetadata, token);
                var info = FileVersionInfo.GetVersionInfo(path);
                var identity = AssemblyName.GetAssemblyName(path);
                string expected = version + ".0";
                if (info.ProductName != AppInfo.Name || info.FileVersion != expected ||
                    info.ProductVersion != expected || identity.Name != Path.GetFileNameWithoutExtension(Binary) ||
                    identity.Version.ToString() != expected)
                    throw new InvalidDataException("程序名称或版本与发布记录不一致。");
                token.ThrowIfCancellationRequested();
                verifiedHashes?.Invoke(exeHash, guideHash);
            }
        }

        private static string WriteFile(ZipArchiveEntry entry, string path, int limit, CancellationToken token)
        {
            if (entry.Length <= 0 || entry.Length > limit) throw new InvalidDataException("更新包内容大小异常。");
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var source = entry.Open())
            using (var sha = SHA256.Create())
            using (var verified = new CryptoStream(output, sha, CryptoStreamMode.Write))
            {
                // Hash the authenticated archive's uncompressed bytes, never the mutable staged file.
                CopyLimited(source, verified, entry.Length, token);
                verified.FlushFinalBlock();
                if (output.Length != entry.Length) throw new InvalidDataException("更新文件不完整。");
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }
    }
}
