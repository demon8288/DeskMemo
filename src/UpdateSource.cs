using System;
using System.Collections.Generic;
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
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeskNotes
{
    // Only fetch the fixed repository's release metadata and Windows archive.
    // Staged files are never executed here.
    internal static class UpdateSource
    {
        private const string ApiLatest = "https://api.github.com/repos/demon8288/DeskMemo/releases/latest";
        private const string Releases = "https://github.com/demon8288/DeskMemo/releases/";
        private const string Binary = AppInfo.Executable;
        private const string Guide = AppInfo.Manual;
        private const int MaxArchive = 16 * 1024 * 1024;
        private const int MaxMetadata = 1024 * 1024;
        private enum Resource { WebAssets, Api, Package }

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
                progress("正在查看最新正式版…");
                var version = WebVersion(client, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (version != null && version <= current) return null;

                Asset asset = null;
                if (version != null)
                {
                    progress("发现新版本 v" + version + "，正在核对更新包…");
                    asset = WebAsset(client, version, cancellation);
                }
                if (asset == null)
                {
                    cancellation.ThrowIfCancellationRequested();
                    progress("正在通过备用通道核对版本…");
                    Version apiVersion;
                    try
                    {
                        var json = Download(client, ApiLatest, MaxMetadata, Resource.Api, cancellation);
                        apiVersion = ReadRelease(json, out asset);
                    }
                    catch (Exception ex) when (version != null &&
                        (ex is InvalidDataException || ex is IOException || ex is TimeoutException))
                    {
                        throw new InvalidDataException("发现新版 v" + version +
                            "，暂时无法核实更新包，未安装。\n" + ex.Message, ex);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    if (version != null && version != apiVersion)
                        throw new InvalidDataException("两处发布信息的版本不一致，已暂停更新，请稍后重试。");
                    if (apiVersion <= current) return null;
                    version = apiVersion;
                }

                cancellation.ThrowIfCancellationRequested();
                progress("发现新版本 v" + version + "，正在下载更新包…");
                // GitHub's web list shows a rounded size. Always enforce a hard
                // byte limit and the full digest, plus exact length when supplied.
                int limit = asset.Size > 0 ? (int)asset.Size : MaxArchive;
                var archive = Download(client, asset.Url, limit, Resource.Package, cancellation);
                cancellation.ThrowIfCancellationRequested();
                progress("正在校验更新包…");
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(archive)).Replace("-", "");
                    if ((asset.Size > 0 && archive.Length != asset.Size) ||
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

        private static bool TryTag(string tag, out Version version)
        {
            version = null;
            return !string.IsNullOrEmpty(tag) && tag.Length <= 33 && tag[0] == 'v' &&
                Version.TryParse(tag.Substring(1), out version) && version.Build >= 0 &&
                version.Revision < 0 && tag == "v" + version;
        }

        private static bool Redirect(int status)
        {
            return status == 301 || status == 302 || status == 303 || status == 307 || status == 308;
        }

        // Only read the redirect; never follow a URL supplied by the page.
        private static Version WebVersion(HttpClient client, CancellationToken cancellation)
        {
            const string prefix = Releases + "tag/";
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var request = new HttpRequestMessage(HttpMethod.Get, Releases + "latest"))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                request.Headers.Accept.ParseAdd("text/html");
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                try
                {
                    using (var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                        timeout.Token).GetAwaiter().GetResult())
                    {
                        if (!Redirect((int)response.StatusCode)) return null;
                        var location = response.Headers.Location;
                        if (location == null || !location.IsAbsoluteUri ||
                            !location.OriginalString.StartsWith(prefix, StringComparison.Ordinal)) return null;
                        Version version;
                        return TryTag(location.OriginalString.Substring(prefix.Length), out version) ? version : null;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is WebException ||
                    ex is IOException || ex is OperationCanceledException || ex is FormatException ||
                    ex is TimeoutException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    return null;
                }
            }
        }

        // The public release page loads the asset list separately. Accept a
        // digest only when GitHub associates it with our exact ZIP in one row.
        // On layout changes the API remains authoritative; never parse free text.
        private static Asset WebAsset(HttpClient client, Version version, CancellationToken cancellation)
        {
            string tag = "v" + version;
            string name = "DeskMemo-" + tag + "-Windows.zip";
            string url = Releases + "download/" + tag + "/" + name;
            try
            {
                byte[] bytes = Download(client, Releases + "expanded_assets/" + tag,
                    MaxMetadata, Resource.WebAssets, cancellation);
                string html = Encoding.UTF8.GetString(bytes);
                var time = TimeSpan.FromMilliseconds(400);
                var rows = Regex.Matches(html, @"<li\b[^>]*>(.*?)</li>", RegexOptions.Singleline, time);
                var links = new Regex(@"<a\b[^>]*\shref=""" + Regex.Escape(new Uri(url).AbsolutePath) +
                    @"""[^>]*>", RegexOptions.None, time);
                string label = "aria-label=\"Copy to clipboard digest for " + name + "\"";
                Asset result = null;
                foreach (Match row in rows)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string content = row.Groups[1].Value;
                    if (!links.IsMatch(content)) continue;
                    if (result != null || links.Matches(content).Count != 1 || content.Contains("<li")) return null;
                    var controls = Regex.Matches(content, @"<clipboard-copy\s[^>]*>", RegexOptions.None, time);
                    if (controls.Count != 1 || !controls[0].Value.Contains(" " + label)) return null;
                    var hashes = Regex.Matches(controls[0].Value, @"\svalue=""(sha256:[a-fA-F0-9]{64})""",
                        RegexOptions.None, time);
                    if (hashes.Count != 1) return null;
                    result = new Asset { Name = name, Url = url, Digest = hashes[0].Groups[1].Value };
                }
                return result;
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException ||
                ex is TimeoutException || ex is RegexMatchTimeoutException)
            {
                cancellation.ThrowIfCancellationRequested();
                return null;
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
                !TryTag(release.Tag, out version) ||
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

        private static InvalidDataException AccessError(HttpResponseMessage response)
        {
            var headers = response.Headers;
            IEnumerable<string> values;
            bool limited = (int)response.StatusCode == 429 || headers.RetryAfter != null ||
                (headers.TryGetValues("X-RateLimit-Remaining", out values) && values.FirstOrDefault() == "0");
            if (!limited) return new InvalidDataException("更新请求被拒绝（403），请检查网络访问权限。");

            var now = DateTimeOffset.UtcNow;
            DateTimeOffset? retry = headers.RetryAfter?.Date;
            TimeSpan? wait = headers.RetryAfter?.Delta;
            if (wait.HasValue && wait.Value > TimeSpan.Zero && wait.Value <= TimeSpan.FromDays(1))
                retry = now.Add(wait.Value);
            long reset;
            if (headers.TryGetValues("X-RateLimit-Reset", out values) &&
                long.TryParse(values.FirstOrDefault(), out reset) &&
                reset > now.ToUnixTimeSeconds() && reset <= now.AddDays(1).ToUnixTimeSeconds())
            {
                var time = DateTimeOffset.FromUnixTimeSeconds(reset);
                if (!retry.HasValue || time > retry) retry = time;
            }
            string when = retry > now && retry <= now.AddDays(1) ?
                "请在本机时间 " + retry.Value.ToLocalTime().ToString("MM-dd HH:mm:ss") + " 后重试。" :
                "请稍后重试。";
            return new InvalidDataException("更新服务暂时限制访问，" + when);
        }

        private static byte[] Download(HttpClient client, string url, int limit, Resource resource,
            CancellationToken cancellation)
        {
            bool package = resource == Resource.Package;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(package ? 90 : resource == Resource.Api ? 20 : 8));
                var token = timeout.Token;
                var uri = new Uri(url);
                try
                {
                    for (int redirects = 0; ; redirects++)
                    {
                        using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                        {
                            request.Headers.Accept.ParseAdd(package ? "application/octet-stream" :
                                resource == Resource.WebAssets ? "text/html" : "application/vnd.github+json");
                            using (var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                                .GetAwaiter().GetResult())
                            {
                                int status = (int)response.StatusCode;
                                if (package && redirects < 3 && Redirect(status))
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
                                    throw AccessError(response);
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
