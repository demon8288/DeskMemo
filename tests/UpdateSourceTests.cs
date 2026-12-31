using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DeskNotes
{
    // Build the application into the same isolated directory first, or pass its EXE path.
    // All archives are synthetic and in memory. No staged executable is launched.
    internal static class UpdateSourceTests
    {
        private const string Latest = "https://api.github.com/repos/demon8288/DeskMemo/releases/latest";
        private const string ReleaseBase = "https://github.com/demon8288/DeskMemo/releases/";
        private const string Page = ReleaseBase + "latest";
        private const string Tags = ReleaseBase + "tag/";
        private const string Expanded = ReleaseBase + "expanded_assets/";
        private const string Download = "https://release-assets.githubusercontent.com/github-production-release-asset/test";
        private const string Exe = AppInfo.Executable, Txt = AppInfo.Manual;
        private static readonly Version Old = new Version(0, 0, 0);
        private static readonly string AssetPage = Expanded + AppInfo.DisplayVersion;
        private static readonly string PackageName = "DeskMemo-" + AppInfo.DisplayVersion + "-Windows.zip";
        private static readonly string PackageUrl = ReleaseBase + "download/" + AppInfo.DisplayVersion + "/" + PackageName;
        private static byte[] fixture, archive;
        private static string root;
        private static int passed;

        private static void Check(bool test, string name)
        {
            if (!test) throw new Exception("Failed: " + name);
            Console.WriteLine("OK " + ++passed + " " + name);
        }

        private static void Reject<T>(Action run, string name) where T : Exception
        {
            try { run(); }
            catch (T) { Check(true, name); return; }
            throw new Exception("Expected " + typeof(T).Name + ": " + name);
        }

        private static byte[] Package(params string[] entries)
        {
            using (var stream = new MemoryStream())
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    foreach (string name in entries)
                    {
                        using (var output = zip.CreateEntry(name).Open())
                        {
                            if (name.EndsWith("/")) continue;
                            byte[] bytes = name.EndsWith(Exe) ? fixture : Encoding.UTF8.GetBytes("模拟使用说明");
                            output.Write(bytes, 0, bytes.Length);
                        }
                    }
                }
                return stream.ToArray();
            }
        }

        private static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        private static string AssetRow(string href, string name, string digest)
        {
            return "<li><a href=\"" + href + "\">" + name + "</a>" +
                "<clipboard-copy aria-label=\"Copy to clipboard digest for " + name +
                "\" value=\"sha256:" + digest + "\" type=\"button\"></clipboard-copy></li>";
        }

        private static string Metadata(byte[] data, string tag = null)
        {
            string digest = Hash(data);
            tag = tag ?? AppInfo.DisplayVersion;
            string zip = "DeskMemo-" + tag + "-Windows.zip";
            return @"{""draft"":false,""prerelease"":false,""html_url"":""" + ReleaseBase + "tag/" + tag +
                @""",""tag_name"":""" + tag + @""",""assets"":[{""name"":""" + zip +
                @""",""state"":""uploaded"",""size"":" + data.Length + @",""digest"":""sha256:" + digest +
                @""",""browser_download_url"":""" + ReleaseBase + "download/" + tag + "/" + zip + @"""}]}";
        }

        private sealed class Server : HttpMessageHandler
        {
            public readonly List<string> Requests = new List<string>();
            public int PageStatus = 302;
            public string Location = Tags + AppInfo.DisplayVersion;
            public string AssetsHtml;
            public bool AssetsOffline;
            public bool PageOffline;
            public CancellationTokenSource CancelOnPage;
            public string Json = Metadata(archive);
            public byte[] PackageBytes = archive;
            public string Redirect = Download;
            public int Status = 200;
            public Action<HttpResponseMessage> ApiHeaders;
            public bool Fail;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                if (request.Method != HttpMethod.Get) throw new Exception("Expected GET, got " + request.Method);
                string url = request.RequestUri.AbsoluteUri;
                Requests.Add(url);
                if (Fail) throw new HttpRequestException("offline");
                if (url == Page)
                {
                    CancelOnPage?.Cancel();
                    token.ThrowIfCancellationRequested();
                    if (PageOffline) throw new HttpRequestException("release page offline");
                    var response = new HttpResponseMessage((HttpStatusCode)PageStatus);
                    if (Location != null) response.Headers.Location = new Uri(Location, UriKind.RelativeOrAbsolute);
                    return Task.FromResult(response);
                }
                if (url.StartsWith(Expanded, StringComparison.Ordinal))
                {
                    if (AssetsOffline) throw new HttpRequestException("assets page offline");
                    if (AssetsHtml == null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                        Content = new StringContent(AssetsHtml, Encoding.UTF8, "text/html")
                    });
                }
                if (url == Latest)
                {
                    var response = new HttpResponseMessage((HttpStatusCode)Status) { Content = new StringContent(Json) };
                    ApiHeaders?.Invoke(response);
                    return Task.FromResult(response);
                }
                if (url.StartsWith(ReleaseBase + "download/") || Redirect == "https://objects.githubusercontent.com/loop")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri(Redirect);
                    return Task.FromResult(redirect);
                }
                if (url != Download) throw new Exception("Unexpected request: " + url);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PackageBytes) });
            }
        }

        private static string NewFolder()
        {
            return Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        }

        private static Version Fetch(Server server, Version version = null, string target = null)
        {
            return UpdateSource.Fetch(version ?? Old, target ?? NewFolder(), _ => {}, CancellationToken.None, server);
        }

        private static void Releases()
        {
            var same = new Server();
            Check(Fetch(same, AppInfo.Version) == null && same.Requests.SequenceEqual(new[] { Page }),
                "current version needs only the official latest release redirect");
            var earlier = new Server { Location = Tags + "v1.2.9", Json = Metadata(archive, "v1.2.9") };
            Check(Fetch(earlier, new Version(1, 2, 10)) == null && earlier.Requests.SequenceEqual(new[] { Page }),
                "numeric page comparison prevents downgrade");
            var earlierApi = new Server { PageOffline = true, Json = Metadata(archive, "v1.2.9") };
            Check(Fetch(earlierApi, new Version(1, 2, 10)) == null && earlierApi.Requests.SequenceEqual(new[] { Page, Latest }),
                "numeric API comparison prevents downgrade");
            foreach (var invalid in new[] { "1.2.0", "v1.2", "v1.2.3.0", "v1.2.3-beta", "v01.2.3", "v1.2.3/extra" })
                Reject<InvalidDataException>(() => Fetch(new Server { PageStatus = 500, Json = Metadata(archive, invalid) }),
                    "reject API tag " + invalid);
            string json = Metadata(archive);
            foreach (string broken in new[] {
                "<html>offline</html>", "null", "{}", json.Replace(@"""draft"":false", @"""draft"":true"),
                json.Replace(@"""prerelease"":false", @"""prerelease"":true"), json.Replace("prerelease", "missing"),
                json.Replace("DeskMemo/releases/tag/", "Another/releases/tag/"), json.Replace("uploaded", "failed"),
                json.Replace("Windows.zip", "Source.zip"), json.Replace("download/", "download/wrong/"),
                json.Replace("sha256:", "sha512:"), json.Replace("digest", "missing"),
                json.Replace(@"""size"":" + archive.Length, @"""size"":999999999")
            })
            {
                var server = new Server { PageStatus = 500, Json = broken };
                Reject<InvalidDataException>(() => Fetch(server, AppInfo.Version), "invalid release cannot be reported as current");
                if (!server.Requests.SequenceEqual(new[] { Page, Latest })) throw new Exception("Invalid release request sequence");
            }
        }

        private static void PageAndApi()
        {
            foreach (int code in new[] { 403, 429 })
            {
                var blockedApi = new Server { Status = code };
                Check(Fetch(blockedApi, AppInfo.Version) == null && blockedApi.Requests.SequenceEqual(new[] { Page }),
                    "current version unaffected by API HTTP " + code);
                var bothBlocked = new Server { PageStatus = code, Status = code };
                Reject<InvalidDataException>(() => Fetch(bothBlocked, AppInfo.Version), "both channels HTTP " + code);
                Check(bothBlocked.Requests.SequenceEqual(new[] { Page, Latest }), "failed check never requests an asset");
            }
            foreach (int code in new[] { 200, 403, 404, 429, 503 })
            {
                var fallback = new Server { PageStatus = code };
                Check(Fetch(fallback, AppInfo.Version) == null && fallback.Requests.SequenceEqual(new[] { Page, Latest }),
                    "ignore Location on HTTP " + code + " and use API");
            }
            var offline = new Server { PageOffline = true };
            Check(Fetch(offline, AppInfo.Version) == null && offline.Requests.SequenceEqual(new[] { Page, Latest }),
                "release page offline, API online");
            foreach (string location in new[] { null, "http://github.com/demon8288/DeskMemo/releases/tag/v1.0.0",
                "https://github.com.example/demon8288/DeskMemo/releases/tag/v1.0.0",
                "https://github.com/other/DeskMemo/releases/tag/v1.0.0",
                "https://github.com/demon8288/Other/releases/tag/v1.0.0",
                "https://user@github.com/demon8288/DeskMemo/releases/tag/v1.0.0",
                "https://github.com:9443/demon8288/DeskMemo/releases/tag/v1.0.0",
                Tags + "v1.0.0?next=1", Tags + "v1.0.0#fragment", Tags + "v1.0.0/extra",
                Tags + "v1.0.0-rc1", Tags + "v1.00.0", Tags + "1.0.0", Tags + "v1.0", Tags + "v1.0.0.0" })
            {
                var server = new Server { Location = location };
                Check(Fetch(server, AppInfo.Version) == null && server.Requests.SequenceEqual(new[] { Page, Latest }),
                    "untrusted Location never followed, API required: " + (location ?? "(absent)"));
            }
            foreach (string tag in new[] { "v1.2.9", "v1.2.10", "v1.2.12" })
            {
                var mismatch = new Server { Location = Tags + "v1.2.11", Json = Metadata(archive, tag) };
                Reject<InvalidDataException>(() => Fetch(mismatch, new Version(1, 2, 10)),
                    "reject conflicting official page v1.2.11 and API " + tag);
                Check(mismatch.Requests.SequenceEqual(new[] { Page, Expanded + "v1.2.11", Latest }), "conflict prevents download");
            }
            using (var cancel = new CancellationTokenSource())
            {
                var interrupted = new Server { CancelOnPage = cancel };
                Reject<OperationCanceledException>(() => UpdateSource.Fetch(Old, NewFolder(), _ => {}, cancel.Token,
                    interrupted), "user cancels the web probe");
                Check(interrupted.Requests.SequenceEqual(new[] { Page }), "no API fallback after cancellation");
            }
        }

        private static void ReleaseAssets()
        {
            string path = new Uri(PackageUrl).AbsolutePath;
            string digest = Hash(archive);
            string asset = AssetRow(path, PackageName, digest);
            string other = AssetRow(path.Replace(PackageName, "other.zip"), "other.zip", new string('a', 64));
            foreach (string malformed in new[] {
                "<html>offline</html>", "<li><a href=\"" + path + "\">" + PackageName + "</a></li>",
                asset.Replace(path, "https://other.example" + path), asset.Replace("/demon8288/", "/another/"),
                asset.Replace("/download/" + AppInfo.DisplayVersion + "/", "/download/v0.0.1/"),
                asset.Replace("digest for " + PackageName, "digest for other.zip"),
                asset.Replace("sha256:", "sha512:"), asset.Replace(digest, "bad"),
                asset.Replace("</a>", "</a></li><li>"), asset + asset, other
            })
            {
                var blocked = new Server { AssetsHtml = malformed, Status = 403 };
                Reject<InvalidDataException>(() => Fetch(blocked), "invalid asset row plus API denial");
                Check(blocked.Requests.SequenceEqual(new[] { Page, AssetPage, Latest }),
                    "unverified page data only falls back to API");
            }
            var badDownload = new Server { AssetsHtml = asset.Replace(digest, new string('b', 64)), Status = 429 };
            string target = NewFolder();
            Reject<InvalidDataException>(() => Fetch(badDownload, Old, target), "bad web digest prevents installation");
            Check(badDownload.Requests.Take(4).SequenceEqual(new[] { Page, AssetPage, PackageUrl, Download }) &&
                !Directory.EnumerateFileSystemEntries(target).Any(), "web digest checked before extraction");
            foreach (var fallback in new[] { new Server { AssetsHtml = "<li>missing digest</li>" },
                new Server { AssetsOffline = true } })
            {
                Check(Fetch(fallback) == AppInfo.Version &&
                    fallback.Requests.SequenceEqual(new[] { Page, AssetPage, Latest, PackageUrl, Download }),
                    "missing or unavailable assets page, same-version API can verify the package");
            }
        }

        private static string FailureMessage(int status, Action<HttpResponseMessage> headers = null)
        {
            var server = new Server { PageStatus = 503, Status = status, ApiHeaders = headers };
            try { Fetch(server, AppInfo.Version); }
            catch (InvalidDataException ex)
            {
                if (!server.Requests.SequenceEqual(new[] { Page, Latest })) throw new Exception("Expected both channels");
                return ex.Message;
            }
            throw new Exception("Expected API error " + status);
        }

        private static void Limits()
        {
            string denied = FailureMessage(403);
            Check(denied.Contains("403") && !denied.Contains("限制"), "plain 403 distinct from a rate limit");
            var reset = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300);
            string localTime = reset.ToLocalTime().ToString("MM-dd HH:mm:ss");
            string limited = FailureMessage(403, r => {
                r.Headers.Add("X-RateLimit-Remaining", "0");
                r.Headers.Add("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString());
            });
            Check(limited.Contains("限制") && limited.Contains(localTime), "exhausted API quota shows local reset time");
            string retry = FailureMessage(429, r => {
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(reset);
            });
            Check(retry.Contains("限制") && retry.Contains(localTime), "429 shows Retry-After as local time");
            string seconds = FailureMessage(429, r => {
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            });
            Check(seconds.Contains("本机时间"), "Retry-After in seconds also shows a retry time");
            string expired = FailureMessage(429, r => {
                r.Headers.Add("X-RateLimit-Reset", reset.AddMinutes(-10).ToUnixTimeSeconds().ToString());
            });
            Check(expired.Contains("限制") && !expired.Contains("本机时间"), "expired reset time is not shown");
        }

        private static void Network()
        {
            foreach (int code in new[] { 403, 404, 429, 500 })
            {
                var server = new Server { Status = code };
                Reject<InvalidDataException>(() => Fetch(server), "newer version but API HTTP " + code);
                Check(server.Requests.SequenceEqual(new[] { Page, AssetPage, Latest }), "no update without verified metadata");
            }
            var offline = new Server { Fail = true };
            Reject<IOException>(() => Fetch(offline), "offline");
            Check(offline.Requests.SequenceEqual(new[] { Page, Latest }), "both offline, never report latest");
            foreach (string redirect in new[] { "http://release-assets.githubusercontent.com/file",
                "https://other.example/file", "https://release-assets.githubusercontent.com:9443/file",
                "https://user@objects.githubusercontent.com/file", "https://objects.githubusercontent.com/loop" })
            {
                var server = new Server { Redirect = redirect };
                Reject<InvalidDataException>(() => Fetch(server), "unsafe redirect or loop");
                Check(server.Requests.Take(4).SequenceEqual(new[] { Page, AssetPage, Latest, PackageUrl }) &&
                    server.Requests.Count <= (redirect.EndsWith("/loop") ? 7 : 4), "redirect bound");
            }
            var cancelled = new Server();
            Reject<OperationCanceledException>(() => UpdateSource.Fetch(Old, NewFolder(), _ => {},
                new CancellationToken(true), cancelled), "cancel before request");
            Check(cancelled.Requests.Count == 0, "cancelled check is offline");
            var corrupt = (byte[])archive.Clone();
            corrupt[0] ^= 1;
            string folder = NewFolder();
            Reject<InvalidDataException>(() => Fetch(new Server { PackageBytes = corrupt }, Old, folder), "digest mismatch");
            Check(!Directory.EnumerateFileSystemEntries(folder).Any(), "digest checked before extraction");
            Reject<InvalidDataException>(() => Fetch(new Server { PackageBytes = archive.Concat(new byte[1]).ToArray() }),
                "body above declared size");
        }

        private static void Packages()
        {
            foreach (string channel in new[] { "web", "API", "web then API" })
            foreach (var data in new[] { archive, Package("便签/", "便签/" + Exe, "便签/" + Txt),
                Package("查哥便签贴\\" + Txt, "查哥便签贴\\" + Exe) })
            {
                string folder = NewFolder();
                var server = new Server { PageOffline = channel == "API", PackageBytes = data, Json = Metadata(data) };
                string[] requests;
                if (channel == "web")
                {
                    server.Status = 403;
                    string path = new Uri(PackageUrl).AbsolutePath;
                    server.AssetsHtml = "<ul>" + AssetRow(path.Replace(PackageName, "other.zip"), "other.zip", new string('a', 64)) +
                        AssetRow(path, PackageName, Hash(data)) + "</ul>";
                    requests = new[] { Page, AssetPage, PackageUrl, Download };
                }
                else
                {
                    requests = channel == "API" ? new[] { Page, Latest, PackageUrl, Download } :
                        new[] { Page, AssetPage, Latest, PackageUrl, Download };
                }
                string exeHash = null, guideHash = null;
                var result = UpdateSource.Fetch(Old, folder, _ => {}, CancellationToken.None, server,
                    (a, b) => { exeHash = a; guideHash = b; });
                Check(result == AppInfo.Version && server.Requests.SequenceEqual(requests) &&
                    Directory.GetFiles(folder).Length == 2 && !Directory.EnumerateDirectories(folder).Any() &&
                    File.ReadAllBytes(Path.Combine(folder, Exe)).SequenceEqual(fixture) &&
                    File.ReadAllText(Path.Combine(folder, Txt)) == "模拟使用说明",
                    "verified files via " + channel);
                using (var sha = SHA256.Create())
                    Check(exeHash == BitConverter.ToString(sha.ComputeHash(fixture)).Replace("-", "") &&
                        guideHash == BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("模拟使用说明"))).Replace("-", ""),
                        "handoff hashes match both original uncompressed files");
            }
            foreach (var data in new[] { Package(Exe), Package(Exe, Txt, "extra.dll"), Package(Exe, Exe),
                Package(Exe, Txt, "Data/notes.json"), Package("Data/" + Exe, "Data/" + Txt),
                Package("../" + Exe, "../" + Txt), Package("nested/app/" + Exe, "nested/app/" + Txt),
                Package("a/" + Exe, "b/" + Txt), Package("/" + Exe, "/" + Txt),
                Package("C:/" + Exe, "C:/" + Txt), Package(Exe, Txt + ":extra"), new byte[] { 2, 3, 4 } })
                Reject<InvalidDataException>(() => Fetch(new Server { Json = Metadata(data), PackageBytes = data }),
                    "unexpected archive entry or layout");
            bool notified = false;
            Reject<InvalidDataException>(() => UpdateSource.Fetch(Old, NewFolder(), _ => {}, CancellationToken.None,
                new Server { Location = Tags + "v60000.1.0", Json = Metadata(archive, "v60000.1.0") }, (a, b) => notified = true),
                "published version differs from executable");
            Check(!notified, "no handoff before executable metadata has been verified");
            string occupied = NewFolder();
            string existing = Path.Combine(occupied, Exe);
            File.WriteAllText(existing, "keep");
            Reject<InvalidDataException>(() => Fetch(new Server(), Old, occupied), "staging folder is not empty");
            Check(File.ReadAllText(existing) == "keep", "existing file untouched");
        }

        public static int Main(string[] args)
        {
            try
            {
                if (args.Length == 1 && args[0] == "--live")
                {
                    // No valid release can be newer. The network smoke test never downloads an executable.
                    var max = new Version(int.MaxValue, int.MaxValue, int.MaxValue);
                    Check(UpdateSource.Fetch(max, null, Console.WriteLine, CancellationToken.None) == null,
                        "GitHub release version check only (no archive download)");
                    return 0;
                }
                string directory = AppDomain.CurrentDomain.BaseDirectory;
                root = Path.Combine(directory, "updates-" + Guid.NewGuid().ToString("N"));
                fixture = File.ReadAllBytes(args.Length > 0 ? args[0] : Path.Combine(directory, Exe));
                archive = Package(Exe, Txt);
                Releases();
                PageAndApi();
                ReleaseAssets();
                Limits();
                Network();
                Packages();
                Console.WriteLine("PASS: " + passed);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
