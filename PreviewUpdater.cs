using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace TrafficLight;

internal static class PreviewUpdater
{
    private const string Repository = "kbm323/Windows-TrafficLight";
    private const string AssetName = "WindowsTrafficLight.exe";
    private const string LegacyAssetName = "TrafficLight.Preview.exe";
    private const string LegacyProduct = "Windows TrafficLight Preview";
    private const string WorkerName = "TrafficLight.Update.exe";
    private const string CandidateName = "candidate.exe";
    private const string BackupName = "previous.exe";
    private const string StagePrefix = ".TrafficLight.Update-";
    private const long MaxAssetSize = 128L * 1024 * 1024;
    private static readonly HttpClient Http = new();

    static PreviewUpdater() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Windows-TrafficLight");

    internal sealed record Update(Version Version, Uri Download, long Size, string Sha256);

    public static bool SupportsSelfUpdate
    {
        [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty location identifies the portable single-file build.")]
        get => Environment.ProcessPath != null && typeof(Program).Assembly.Location.Length == 0;
    }

    public static async Task<Update?> CheckAsync(CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        string json = await Http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest", timeout.Token);
        return ReadRelease(json, ReadVersion(Environment.ProcessPath!));
    }

    internal static Update? ReadRelease(string json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}")
            throw new InvalidDataException("Unexpected release metadata.");
        if (version <= current) return null;

        var releaseAssets = release.GetProperty("assets");
        var assets = releaseAssets.EnumerateArray().Where(asset => asset.GetProperty("name").GetString() == AssetName).ToArray();
        if (assets.Length == 0)
            assets = releaseAssets.EnumerateArray().Where(asset => asset.GetProperty("name").GetString() == LegacyAssetName).ToArray();
        if (assets.Length != 1 || assets[0].GetProperty("state").GetString() != "uploaded")
            throw new InvalidDataException("The release does not contain the expected executable.");
        var assetFile = assets[0];
        long size = assetFile.GetProperty("size").GetInt64();
        string digest = assetFile.GetProperty("digest").GetString() ?? "";
        var download = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{assetFile.GetProperty("name").GetString()}");
        if (size <= 0 || size > MaxAssetSize || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !IsSha256(digest[7..]) ||
            !string.Equals(assetFile.GetProperty("browser_download_url").GetString(), download.AbsoluteUri, StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected executable metadata.");
        return new Update(version, download, size, digest[7..]);
    }

    public static async Task PrepareAsync(Update update, CancellationToken cancellation)
    {
        string target = Environment.ProcessPath ?? throw new InvalidOperationException();
        string stageId = Guid.NewGuid().ToString("N");
        string stage = StagePath(target, stageId);
        Directory.CreateDirectory(stage);
        bool handedOff = false;
        try
        {
            string candidate = Path.Combine(stage, CandidateName);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            await DownloadAsync(update, candidate, timeout.Token);
            if (ReadVersion(candidate) != update.Version) throw new InvalidDataException("Unexpected executable version.");

            string helper = Path.Combine(stage, WorkerName);
            File.Copy(target, helper);
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyName(stageId));
            using var process = Start(helper, "--apply-update", target,
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture), stageId, update.Sha256);
            bool accepted = await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(15)), cancellation);
            if (!accepted) throw new IOException("The update helper did not start.");
            handedOff = true;
        }
        finally
        {
            if (!handedOff) TryCleanStage(stage);
        }
    }

    private static async Task DownloadAsync(Update update, string path, CancellationToken cancellation)
    {
        using var response = await Http.GetAsync(update.Download, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long declared && declared != update.Size)
            throw new InvalidDataException("Unexpected download length.");
        await using var input = await response.Content.ReadAsStreamAsync(cancellation);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long downloaded = 0;
        int count;
        while ((count = await input.ReadAsync(buffer.AsMemory(), cancellation)) > 0)
        {
            downloaded += count;
            if (downloaded > update.Size) throw new InvalidDataException("Download exceeded the expected length.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
        }
        if (downloaded != update.Size || !HashMatches(hash.GetHashAndReset(), update.Sha256))
            throw new InvalidDataException("The executable did not match its release checksum.");
    }

    public static int Apply(string target, int parentId, string stageId, string sha256)
    {
        string stage;
        try
        {
            target = Path.GetFullPath(target);
            stage = StagePath(target, stageId);
            if (!SamePath(Environment.ProcessPath, Path.Combine(stage, WorkerName)) ||
                IsLink(stage) || IsLink(target) || !IsSha256(sha256) ||
                !Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                return 2;

            using var parent = Process.GetProcessById(parentId);
            if (!SamePath(parent.MainModule?.FileName, target)) return 2;
            string candidate = Path.Combine(stage, CandidateName);
            if (IsLink(candidate) || ReadVersion(candidate) <= ReadVersion(target)) return 2;
            using (var stream = File.OpenRead(candidate))
                if (stream.Length > MaxAssetSize || !HashMatches(SHA256.HashData(stream), sha256)) return 2;
            using (var ready = EventWaitHandle.OpenExisting(ReadyName(stageId))) ready.Set();
            if (!parent.WaitForExit(30000)) return 3;
        }
        catch (Exception error) when (IsUpdateError(error) || error is WaitHandleCannotBeOpenedException or ArgumentException)
        {
            return 2;
        }

        try
        {
            InstallAndRestart(target, stage, path => Restart(path, stageId));
            return 0;
        }
        catch (Exception error) when (IsUpdateError(error))
        {
            Preferences.TryLoad(out var settings);
            CultureInfo.CurrentUICulture = Texts.CultureFor(settings.Language);
            Debug.WriteLine(error);
            string key = File.Exists(Path.Combine(stage, BackupName)) ? "UpdateRecovery" : "UpdateInstallError";
            MessageBox.Show(string.Format(Texts.Get(key), Path.Combine(stage, BackupName)), Texts.Product,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    internal static void InstallAndRestart(string target, string stage, Action<string> restart)
    {
        string candidate = Path.Combine(stage, CandidateName);
        string backup = Path.Combine(stage, BackupName);
        try
        {
            File.Replace(candidate, target, backup);
            restart(target);
        }
        catch (Exception error) when (IsUpdateError(error))
        {
            if (File.Exists(backup))
            {
                if (File.Exists(target)) File.Replace(backup, target, null);
                else File.Move(backup, target);
            }
            if (File.Exists(target)) restart(target);
            throw;
        }
    }

    public static void CleanupAfterRestart(string stageId, int workerId)
    {
        if (Environment.ProcessPath is not string target || !Guid.TryParseExact(stageId, "N", out _)) return;
        string stage = StagePath(target, stageId);
        if (!Directory.Exists(stage) || IsLink(stage)) return;
        try
        {
            using var worker = Process.GetProcessById(workerId);
            if (!SamePath(worker.MainModule?.FileName, Path.Combine(stage, WorkerName)) || !worker.WaitForExit(10000))
                return;
        }
        catch (ArgumentException) { } // The helper already exited.
        catch (Exception error) when (IsUpdateError(error)) { return; }
        TryCleanStage(stage);
    }

    private static void TryCleanStage(string stage)
    {
        try
        {
            if (IsLink(stage)) return;
            File.Delete(Path.Combine(stage, CandidateName));
            File.Delete(Path.Combine(stage, BackupName));
            File.Delete(Path.Combine(stage, WorkerName));
            Directory.Delete(stage);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
        }
    }

    private static void Restart(string target, string stageId)
    {
        using var newProcess = Start(target, "--finish-update", stageId,
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (newProcess.WaitForExit(1000) && newProcess.ExitCode != 0)
            throw new IOException("The updated application did not start.");
    }

    private static Process Start(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Could not start update process.");
    }

    private static bool SamePath(string? first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static Version ReadVersion(string exe)
    {
        var info = FileVersionInfo.GetVersionInfo(exe);
        if (info.ProductName is not (Texts.Product or LegacyProduct) || !Version.TryParse(info.ProductVersion?.Split('+')[0], out var version) ||
            version.Build < 0)
            throw new InvalidDataException("Unexpected program identity.");
        return new Version(version.Major, version.Minor, version.Build);
    }

    private static string StagePath(string target, string stageId) => Guid.TryParseExact(stageId, "N", out _)
        ? Path.Combine(Path.GetDirectoryName(target)!, StagePrefix + stageId)
        : throw new ArgumentException("Invalid update directory.");

    private static string ReadyName(string stageId) => @"Local\WindowsTrafficLight.Preview.Update." + stageId;
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
    internal static bool HashMatches(byte[] hash, string expected) =>
        IsSha256(expected) && CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(expected));

    public static bool IsUpdateError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        System.ComponentModel.Win32Exception or HttpRequestException or JsonException or InvalidOperationException or
        KeyNotFoundException or OperationCanceledException;
}
