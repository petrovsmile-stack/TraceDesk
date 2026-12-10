extern alias installer;

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using TraceDesk.Avalonia;
using TraceDesk.Updates;
using Updater = installer::TraceDesk.Updates.Program;

internal static class UpdatePackageChecks
{
    internal static async Task RunAsync()
    {
        var temp = Directory.CreateTempSubdirectory("tracedesk-updates-check-");
        try
        {
            var bundle = new UpdateBundle("win-x64", "TraceDesk-win-x64", "TraceDesk.exe", "TraceDesk.Updater.exe", "coreclr.dll");
            var target = Path.Combine(temp.FullName, "app");
            Directory.CreateDirectory(target);
            string[] installed = [bundle.Executable, bundle.Updater, bundle.Runtime, bundle.AppAssembly, "TraceDesk.Core.dll"];
            foreach (var file in installed)
                File.WriteAllText(Path.Combine(target, file), "old");
            File.WriteAllLines(Path.Combine(target, UpdateBundle.Manifest), installed);

            string zip = Path.Combine(temp.FullName, "fixture.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.GetFiles(target))
                {
                    using var entry = new StreamWriter(archive.CreateEntry(bundle.ArchiveRoot + "/" + Path.GetFileName(file)).Open());
                    entry.Write(Path.GetFileName(file) == UpdateBundle.Manifest ? File.ReadAllText(file) : "new");
                }
            }
            byte[] data = File.ReadAllBytes(zip);
            var package = new UpdatePackage(new Uri("https://github.com/fixture.zip"), data.Length, Convert.ToHexString(SHA256.HashData(data)));
            using var http = new HttpClient(new ArchiveReply(data));
            var download = new UpdateDownload(http);
            var progress = new Progress<int>();

            await ExpectInvalidAsync(() => download.PrepareAsync("99.0.0", package with { Sha256 = new string('0', 64) },
                bundle, target, bundle.Executable, progress, default));
            if (Directory.EnumerateDirectories(temp.FullName).Count() != 1)
                throw new InvalidOperationException("A corrupt download must be removed.");

            foreach (string missing in new[] { bundle.AppAssembly, "TraceDesk.Core.dll" })
            {
                string incomplete = Path.Combine(temp.FullName, missing + ".zip");
                File.Copy(zip, incomplete);
                using (var archive = ZipFile.Open(incomplete, ZipArchiveMode.Update))
                    archive.GetEntry(bundle.ArchiveRoot + "/" + missing)!.Delete();
                await ExpectInvalidAsync(() => Task.Run(() => UpdateDownload.Unpack(incomplete,
                    Path.Combine(temp.FullName, "stage-" + missing), bundle, bundle.Executable, default)));
            }

            // An update can repair a missing dependency in the installed copy.
            File.Delete(Path.Combine(target, "TraceDesk.Core.dll"));

            var prepared = await download.PrepareAsync("99.0.0", package, bundle, target, bundle.Executable, progress, default);
            string executable = Path.Combine(target, bundle.Executable);
            if (File.ReadAllText(executable) != "old" || File.ReadAllText(Path.Combine(prepared.Stage, "new", bundle.Executable)) != "new")
                throw new InvalidOperationException("Downloading must prepare an isolated copy without changing the installed release.");

            await ExpectInvalidAsync(() => Updater.ReplaceAsync(target, prepared.Stage,
                () => throw new InvalidDataException("Simulated failed startup")));
            if (File.ReadAllText(executable) != "old") throw new InvalidOperationException("A failed launch must restore the old version.");
            prepared.Discard();

            prepared = await download.PrepareAsync("99.0.0", package, bundle, target, bundle.Executable, progress, default);
            await Updater.ReplaceAsync(target, prepared.Stage, () => File.ReadAllText(executable) == "new"
                ? Task.CompletedTask : throw new InvalidOperationException("The new binary must be in the original installation before launch."));
            if (File.ReadAllText(executable) != "new" || !File.Exists(Path.Combine(target, "TraceDesk.Core.dll"))
                || Directory.Exists(Path.Combine(prepared.Stage, "previous")))
                throw new InvalidOperationException("A confirmed launch must complete the replacement.");
            prepared.Discard();

            string unsafeZip = Path.Combine(temp.FullName, "unsafe.zip");
            using (var archive = ZipFile.Open(unsafeZip, ZipArchiveMode.Create))
                archive.CreateEntry(bundle.ArchiveRoot + "/../outside.txt");
            await ExpectInvalidAsync(() => Task.Run(() => UpdateDownload.Unpack(unsafeZip, temp.FullName, bundle, bundle.Executable, default)));
            if (File.Exists(Path.Combine(temp.FullName, "outside.txt"))) throw new InvalidOperationException("An archive cannot escape staging.");

            File.WriteAllText(Path.Combine(target, "personal.txt"), "keep");
            await ExpectInvalidAsync(() => download.PrepareAsync("99.0.0", package, bundle, target, bundle.Executable, progress, default));
            if (File.ReadAllText(Path.Combine(target, "personal.txt")) != "keep")
                throw new InvalidOperationException("Unknown files in the installation must be preserved.");

            Console.WriteLine("Update download, verification, installation and rollback checks passed.");
        }
        finally { temp.Delete(true); }
    }

    private static async Task ExpectInvalidAsync(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("The invalid update should have failed.");
    }

    private sealed class ArchiveReply(byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) });
    }
}
