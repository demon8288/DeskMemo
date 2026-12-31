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
        private const string Download = "https://release-assets.githubusercontent.com/github-production-release-asset/test";
        private const string Exe = AppInfo.Executable, Txt = AppInfo.Manual;
        private static readonly Version Old = new Version(0, 0, 0);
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

        private static string Metadata(byte[] data, string tag = null)
        {
            string digest;
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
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
            public string Json = Metadata(archive);
            public byte[] PackageBytes = archive;
            public string Redirect = Download;
            public int Status = 200;
            public bool Fail;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                string url = request.RequestUri.AbsoluteUri;
                Requests.Add(url);
                if (Fail) throw new HttpRequestException("offline");
                if (url == Latest)
                    return Task.FromResult(new HttpResponseMessage((HttpStatusCode)Status) { Content = new StringContent(Json) });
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
            Check(Fetch(same, AppInfo.Version) == null && same.Requests.SequenceEqual(new[] { Latest }),
                "current version queries only release metadata");
            var earlier = new Server { Json = Metadata(archive, "v1.2.9") };
            Check(Fetch(earlier, new Version(1, 2, 10)) == null && earlier.Requests.Count == 1, "numeric comparison prevents downgrade");
            foreach (var invalid in new[] { "1.2.0", "v1.2", "v1.2.3.0", "v1.2.3-beta", "v01.2.3", "v1.2.3/extra" })
                Reject<InvalidDataException>(() => Fetch(new Server { Json = Metadata(archive, invalid) }), "reject tag " + invalid);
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
                var server = new Server { Json = broken };
                Reject<InvalidDataException>(() => Fetch(server, AppInfo.Version), "invalid release cannot be reported as current");
                if (server.Requests.Count != 1) throw new Exception("Invalid release initiated a download");
            }
        }

        private static void Network()
        {
            foreach (int code in new[] { 403, 404, 429, 500 })
                Reject<InvalidDataException>(() => Fetch(new Server { Status = code }), "HTTP " + code);
            Reject<IOException>(() => Fetch(new Server { Fail = true }), "offline");
            foreach (string redirect in new[] { "http://release-assets.githubusercontent.com/file",
                "https://other.example/file", "https://release-assets.githubusercontent.com:9443/file",
                "https://user@objects.githubusercontent.com/file", "https://objects.githubusercontent.com/loop" })
            {
                var server = new Server { Redirect = redirect };
                Reject<InvalidDataException>(() => Fetch(server), "unsafe redirect or loop");
                Check(server.Requests.Count <= (redirect.EndsWith("/loop") ? 5 : 2), "redirect bound");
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
            foreach (var data in new[] { archive, Package("便签/", "便签/" + Exe, "便签/" + Txt),
                Package("查哥便签贴\\" + Txt, "查哥便签贴\\" + Exe) })
            {
                string folder = NewFolder();
                var server = new Server { PackageBytes = data, Json = Metadata(data) };
                string exeHash = null, guideHash = null;
                var result = UpdateSource.Fetch(Old, folder, _ => {}, CancellationToken.None, server,
                    (a, b) => { exeHash = a; guideHash = b; });
                Check(result == AppInfo.Version && server.Requests.Count == 3 &&
                    Directory.GetFiles(folder).Length == 2 && !Directory.EnumerateDirectories(folder).Any() &&
                    File.ReadAllBytes(Path.Combine(folder, Exe)).SequenceEqual(fixture) &&
                    File.ReadAllText(Path.Combine(folder, Txt)) == "模拟使用说明", "verified portable files at staging root");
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
                new Server { Json = Metadata(archive, "v60000.1.0") }, (a, b) => notified = true),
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
                        "GitHub metadata and release asset contract");
                    return 0;
                }
                string directory = AppDomain.CurrentDomain.BaseDirectory;
                root = Path.Combine(directory, "updates-" + Guid.NewGuid().ToString("N"));
                fixture = File.ReadAllBytes(args.Length > 0 ? args[0] : Path.Combine(directory, Exe));
                archive = Package(Exe, Txt);
                Releases();
                Network();
                Packages();
                Console.WriteLine("PASS: " + passed);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
