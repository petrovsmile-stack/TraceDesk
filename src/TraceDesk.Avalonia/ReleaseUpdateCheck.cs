using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TraceDesk.Avalonia;

internal sealed class ReleaseUpdateCheck(HttpClient http, string? rid = null)
{
    private const string Repository = "petrovsmile-stack/TraceDesk-releases";
    private const int PageSize = 100;

    internal async Task<UpdateRelease?> FindAsync(string installedVersion, CancellationToken cancellationToken = default)
    {
        var installed = ReleaseVersion.Parse(installedVersion)
            ?? throw new InvalidDataException("The installed TraceDesk version is invalid.");
        var newest = installed;
        UpdateRelease? update = null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        for (int page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Repository}/releases?per_page={PageSize}&page={page}");
            request.Headers.UserAgent.ParseAdd("TraceDesk");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var releases = await response.Content.ReadFromJsonAsync<GitHubRelease?[]>(cancellationToken: timeout.Token)
                .ConfigureAwait(false) ?? throw new InvalidDataException("GitHub returned no release list.");

            foreach (var release in releases)
            {
                if (release is null || release.Draft || ReleaseVersion.Parse(release.Tag) is not { } version) continue;
                if (!installed.IsPrerelease && (release.Prerelease || version.IsPrerelease)) continue;
                if (version.CompareTo(newest) <= 0) continue;

                newest = version;
                var repository = $"https://github.com/{Repository}/releases";
                var tag = Uri.EscapeDataString(release.Tag);
                update = new UpdateRelease(release.Tag, new Uri($"{repository}/tag/{tag}"),
                    SelectPackage(release, repository, tag, rid));
            }

            if (releases.Length < PageSize) return update;
        }
    }

    private static UpdatePackage? SelectPackage(GitHubRelease release, string repository, string tag, string? rid)
    {
        if (rid is null || release.Assets is null) return null;
        var version = release.Tag.TrimStart('v', 'V');
        foreach (var asset in release.Assets)
        {
            if (asset is not { Name: { } name, Digest: { } digest, Size: > 0 and <= UpdatePackage.MaxSize }) continue;
            if (name != $"TraceDesk-{version}-{rid}.zip" && name != $"TraceDesk-Avalonia-{version}-{rid}.zip") continue;
            if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71 ||
                !digest.AsSpan(7).ToString().All(char.IsAsciiHexDigit)) continue;
            return new(new Uri($"{repository}/download/{tag}/{Uri.EscapeDataString(name)}"), asset.Size, digest[7..]);
        }

        return null;
    }

    internal sealed record UpdateRelease(string Tag, Uri Page, UpdatePackage? Package);

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name"), JsonRequired] string Tag,
        [property: JsonRequired] bool Draft,
        [property: JsonRequired] bool Prerelease,
        GitHubAsset?[]? Assets);

    private sealed record GitHubAsset(string? Name, long Size, string? Digest);

    private sealed record ReleaseVersion(Version Number, string[] Prerelease)
    {
        private static readonly Regex TagPattern = new(
            @"\A[vV]?((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
            RegexOptions.NonBacktracking);

        internal bool IsPrerelease => Prerelease.Length > 0;

        internal static ReleaseVersion? Parse(string? tag)
        {
            if (tag is null) return null;
            var match = TagPattern.Match(tag);
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var number)) return null;

            var prerelease = match.Groups[2].Success ? match.Groups[2].Value.Split('.') : [];
            if (prerelease.Any(part => part.Length > 1 && part[0] == '0' && part.All(char.IsAsciiDigit))) return null;
            return new ReleaseVersion(number, prerelease);
        }

        internal int CompareTo(ReleaseVersion other)
        {
            int number = Number.CompareTo(other.Number);
            if (number != 0) return number;
            if (IsPrerelease != other.IsPrerelease) return IsPrerelease ? -1 : 1;

            for (int i = 0; i < Math.Min(Prerelease.Length, other.Prerelease.Length); i++)
            {
                var left = Prerelease[i];
                var right = other.Prerelease[i];
                bool leftNumeric = left.All(char.IsAsciiDigit);
                bool rightNumeric = right.All(char.IsAsciiDigit);
                if (leftNumeric != rightNumeric) return leftNumeric ? -1 : 1;
                if (leftNumeric && left.Length != right.Length) return left.Length.CompareTo(right.Length);

                int order = string.CompareOrdinal(left, right);
                if (order != 0) return order;
            }

            return Prerelease.Length.CompareTo(other.Prerelease.Length);
        }
    }
}
