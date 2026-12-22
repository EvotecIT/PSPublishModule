using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using NuGet.Packaging;
using NuGet.Versioning;

namespace PowerForge;

/// <summary>
/// Shared host service for verifying published GitHub, NuGet, and PowerShell repository targets.
/// </summary>
public sealed partial class PublishVerificationHostService : IDisposable
{

    private readonly HttpClient _httpClient;
    private readonly PowerShellRepositoryResolver _powerShellRepositoryResolver;
    private readonly ModuleManifestMetadataReader _moduleManifestMetadataReader;
    private readonly bool _ownsHttpClient;

    /// <summary>
    /// Creates a new verification host service with a default <see cref="HttpClient"/>.
    /// </summary>
    public PublishVerificationHostService()
        : this(
            new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = true
            }) {
                Timeout = TimeSpan.FromSeconds(20)
            },
            new PowerShellRepositoryResolver(),
            new ModuleManifestMetadataReader(),
            ownsHttpClient: true)
    {
    }

    /// <summary>
    /// Creates a new verification host service using the provided HTTP client and repository resolver.
    /// </summary>
    public PublishVerificationHostService(
        HttpClient httpClient,
        PowerShellRepositoryResolver powerShellRepositoryResolver)
        : this(httpClient, powerShellRepositoryResolver, new ModuleManifestMetadataReader(), ownsHttpClient: false)
    {
    }

    internal PublishVerificationHostService(
        HttpClient httpClient,
        PowerShellRepositoryResolver powerShellRepositoryResolver,
        ModuleManifestMetadataReader moduleManifestMetadataReader)
        : this(httpClient, powerShellRepositoryResolver, moduleManifestMetadataReader, ownsHttpClient: false)
    {
    }

    internal PublishVerificationHostService(
        HttpClient httpClient,
        PowerShellRepositoryResolver powerShellRepositoryResolver,
        ModuleManifestMetadataReader moduleManifestMetadataReader,
        bool ownsHttpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _powerShellRepositoryResolver = powerShellRepositoryResolver ?? throw new ArgumentNullException(nameof(powerShellRepositoryResolver));
        _moduleManifestMetadataReader = moduleManifestMetadataReader ?? throw new ArgumentNullException(nameof(moduleManifestMetadataReader));
        _ownsHttpClient = ownsHttpClient;

        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PowerForge");
        }
    }

    /// <summary>
    /// Verifies a previously published target.
    /// </summary>
    public Task<PublishVerificationResult> VerifyAsync(PublishVerificationRequest request, CancellationToken cancellationToken = default)
    {
        FrameworkCompatibility.NotNull(request, nameof(request));

        return request.TargetKind switch
        {
            "GitHub" => VerifyGitHubAsync(request, cancellationToken),
            "NuGet" => VerifyNuGetAsync(request, cancellationToken),
            "PowerShellRepository" => VerifyPowerShellRepositoryAsync(request, cancellationToken),
            _ => Task.FromResult(new PublishVerificationResult {
                Status = PublishVerificationStatus.Skipped,
                Summary = $"Verification is not implemented for {request.TargetKind} targets yet."
            })
        };
    }

    // A release report is portable data. It never opts into Studio's local paths or feed discovery.
    internal Task<PublishVerificationResult> VerifyPublicReleaseAsync(PublishVerificationRequest request, CancellationToken cancellationToken)
    {
        if (request.SourcePath is not null || !string.IsNullOrEmpty(request.RootPath))
            return Task.FromResult(Failed("Release verification accepts recorded public targets without local paths."));

        return request.TargetKind switch
        {
            "NuGet" when request.Destination is null =>
                Task.FromResult(Skipped("Automatic release verification supports public NuGet.org packages.")),
            "NuGet" when string.Equals(request.Destination, "https://api.nuget.org/v3/index.json", StringComparison.OrdinalIgnoreCase) &&
                         HasPublicPackageIdentity(request) => VerifyNuGetAsync(request, cancellationToken),
            "PowerShellRepository" when HasPublicPackageIdentity(request) => VerifyPowerShellRepositoryAsync(request, cancellationToken),
            "GitHub" when TryGetPublicGitHubTagUri(request, out var uri) => VerifyGitHubAssetsAsync(uri!, request, cancellationToken),
            "Unrecorded" => Task.FromResult(Skipped("This publication did not record an exact public target.")),
            _ => Task.FromResult(Failed("Expected an exact NuGet.org, PowerShell Gallery, or public GitHub release target."))
        };
    }

    private static bool HasPublicPackageIdentity(PublishVerificationRequest request)
        => ReadRecordedIdentity(request) is { } identity &&
           PackageIdValidator.IsValidPackageId(identity.Id) &&
           NuGetVersion.TryParse(identity.Version, out _);

    private static bool TryGetPublicGitHubTagUri(PublishVerificationRequest request, out Uri? uri)
    {
        if (string.IsNullOrWhiteSpace(request.Version) ||
            !Uri.TryCreate(request.Destination, UriKind.Absolute, out uri) ||
            !IsPublicHttpsUri(uri) || !uri.IsDefaultPort ||
            !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            uri = null;
            return false;
        }

        string[] path = uri.Segments;
        return path.Length == 7 && path[1] == "repos/" && path[4] == "releases/" && path[5] == "tags/" &&
               path[6] == Uri.EscapeDataString(request.Version!);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<PublishVerificationResult> VerifyGitHubAsync(PublishVerificationRequest request, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(request.Destination, UriKind.Absolute, out var uri))
        {
            return Failed("GitHub destination URL was not recorded.");
        }

        if (request.Version is not null)
            return await VerifyGitHubAssetsAsync(uri, request, cancellationToken).ConfigureAwait(false);

        var response = await SendProbeAsync(uri, cancellationToken).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            return Failed("GitHub release probe did not return a success status.");
        }

        var statusCode = response.StatusCode.GetValueOrDefault();
        return Verified($"GitHub release probe succeeded with {(int)statusCode} {statusCode}.");
    }

    private async Task<PublishVerificationResult> VerifyGitHubAssetsAsync(Uri uri, PublishVerificationRequest target, CancellationToken cancellationToken)
    {
        if (!IsPublicHttpsUri(uri) || !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            return Failed("Expected a public GitHub release API URL.");

        try
        {
            using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return GitHubProbeFailed(target.TargetName, response);

            using var stream = await FrameworkCompatibility.ReadAsStreamAsync(response.Content, cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var release = document.RootElement;
            if (release.ValueKind != JsonValueKind.Object ||
                !release.TryGetProperty("tag_name", out var tag) ||
                tag.ValueKind != JsonValueKind.String || tag.GetString() != target.Version)
                return Failed($"GitHub returned a different tag for {target.TargetName}.");

            if (!release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False)
                return NotVisible($"GitHub release {target.TargetName} is not public yet.");

            var missing = new HashSet<string>(target.ExpectedAssets ?? Array.Empty<string>(), StringComparer.Ordinal);
            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind == JsonValueKind.Object &&
                        asset.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String &&
                        state.GetString() == "uploaded" &&
                        asset.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                    {
                        missing.Remove(name.GetString()!);
                    }
                }
            }

            return missing.Count == 0
                ? Verified($"GitHub release {target.TargetName} exposes all {target.ExpectedAssets?.Length ?? 0} expected assets.")
                : NotVisible($"GitHub release {target.TargetName} is missing: {string.Join(", ", missing.OrderBy(name => name, StringComparer.Ordinal))}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return ProbeFailed($"GitHub release {target.TargetName}", null);
        }
        catch (JsonException)
        {
            return Failed($"GitHub returned invalid release data for {target.TargetName}.");
        }
    }

    private static PublishVerificationResult GitHubProbeFailed(string targetName, HttpResponseMessage response)
    {
        var result = ProbeFailed($"GitHub release {targetName}", response.StatusCode);
        if (response.StatusCode != HttpStatusCode.Forbidden && (int)response.StatusCode != 429)
            return result;

        var now = DateTimeOffset.UtcNow;
        var retryAfter = response.Headers.RetryAfter;
        bool exhausted = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0");
        if (!exhausted && retryAfter is null && (int)response.StatusCode != 429)
            return result;

        result.Retryable = true;
        result.RetryNotBeforeUtc = retryAfter?.Delta is { } delay ? now.Add(delay) : retryAfter?.Date;
        if (exhausted && response.Headers.TryGetValues("X-RateLimit-Reset", out var resets) &&
            long.TryParse(resets.FirstOrDefault(), out long reset) && reset >= 0 &&
            reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            var resetsAt = DateTimeOffset.FromUnixTimeSeconds(reset);
            if (result.RetryNotBeforeUtc is not { } next || resetsAt > next)
                result.RetryNotBeforeUtc = resetsAt;
        }
        result.RetryNotBeforeUtc ??= now.AddMinutes(1);
        return result;
    }

    private async Task<PublishVerificationResult> VerifyNuGetAsync(PublishVerificationRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Destination))
        {
            return Skipped("NuGet destination URL was not recorded, so remote verification was skipped.");
        }

        var recorded = ReadRecordedIdentity(request);
        if (recorded is null && (string.IsNullOrWhiteSpace(request.SourcePath) || !File.Exists(request.SourcePath)))
            return Failed("NuGet package path is missing or no longer exists locally.");

        var identity = recorded ?? TryReadPackageIdentity(request.SourcePath!);
        if (identity is null)
        {
            return Failed("NuGet package identity could not be read from the .nupkg.");
        }

        var destination = request.Destination!;
        var probeUri = await ResolveNuGetPackageProbeUriAsync(destination, identity, cancellationToken, requirePublicHttps: recorded is not null).ConfigureAwait(false);
        if (probeUri is null)
        {
            return Skipped("Could not derive a public package endpoint from the configured NuGet source.");
        }

        if (recorded != null && request.NuGetContentHash != null &&
            probeUri.Host.Equals("api.nuget.org", StringComparison.OrdinalIgnoreCase))
            return await VerifyNuGetContentAsync(probeUri, identity, request.NuGetContentHash, cancellationToken).ConfigureAwait(false);

        var response = await SendProbeAsync(probeUri, cancellationToken).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            return ProbeFailed($"Package {identity.Id} {identity.Version} at {probeUri.Host}", response.StatusCode);
        }

        return Verified($"Package probe succeeded for {identity.Id} {identity.Version} against {probeUri.Host}.");
    }

    private async Task<PublishVerificationResult> VerifyPowerShellRepositoryAsync(PublishVerificationRequest request, CancellationToken cancellationToken)
    {
        if (ReadRecordedIdentity(request) is { } releasedModule)
        {
            if (!string.Equals(request.Destination, "PSGallery", StringComparison.OrdinalIgnoreCase))
                return Skipped("Automatic release verification for PowerShell modules supports the public PowerShell Gallery.");

            var uri = new Uri($"https://www.powershellgallery.com/api/v2/package/{Uri.EscapeDataString(releasedModule.Id)}/{Uri.EscapeDataString(releasedModule.Version)}");
            var response = await SendProbeAsync(uri, cancellationToken).ConfigureAwait(false);
            return response.Succeeded
                ? Verified($"PowerShell Gallery serves {releasedModule.Id} {releasedModule.Version}.")
                : ProbeFailed($"PowerShell Gallery module {releasedModule.Id} {releasedModule.Version}", response.StatusCode);
        }

        if (string.IsNullOrWhiteSpace(request.SourcePath) || !Directory.Exists(request.SourcePath))
        {
            return Failed("Module package path is missing or no longer exists locally.");
        }

        var manifestPath = Directory.EnumerateFiles(request.SourcePath, "*.psd1", SearchOption.AllDirectories)
            .FirstOrDefault(path => !path.Contains($"{Path.DirectorySeparatorChar}en-US{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(manifestPath))
        {
            return Failed("Module manifest was not found for PSGallery verification.");
        }

        ModuleManifestMetadata metadata;
        try
        {
            metadata = _moduleManifestMetadataReader.Read(manifestPath);
        }
        catch
        {
            return Failed("Module manifest could not be read for PSGallery verification.");
        }

        var moduleVersion = string.IsNullOrWhiteSpace(metadata.PreRelease)
            ? metadata.ModuleVersion
            : $"{metadata.ModuleVersion}-{metadata.PreRelease}";
        var destination = request.Destination ?? "PSGallery";
        if (destination.Equals("PSGallery", StringComparison.OrdinalIgnoreCase))
        {
            var url = new Uri($"https://www.powershellgallery.com/packages/{metadata.ModuleName}/{moduleVersion}");
            var galleryResponse = await SendProbeAsync(url, cancellationToken).ConfigureAwait(false);
            if (!galleryResponse.Succeeded)
            {
                return Failed($"PSGallery probe failed for {metadata.ModuleName} {moduleVersion}.");
            }

            return Verified($"PSGallery probe succeeded for {metadata.ModuleName} {moduleVersion}.");
        }

        var resolvedRepository = await _powerShellRepositoryResolver.ResolveAsync(request.RootPath, destination, cancellationToken).ConfigureAwait(false);
        if (resolvedRepository is null)
        {
            return Failed($"PowerShell repository '{destination}' could not be resolved to a probeable endpoint.");
        }

        var probeUri = await ResolveNuGetPackageProbeUriAsync(
            resolvedRepository.SourceUri ?? resolvedRepository.PublishUri ?? destination,
            new NuGetPackageIdentity(metadata.ModuleName, moduleVersion),
            cancellationToken).ConfigureAwait(false);
        if (probeUri is null)
        {
            return Skipped($"PowerForgeStudio could not derive a probeable package endpoint from {resolvedRepository.DisplaySource}.");
        }

        var probeResponse = await SendProbeAsync(probeUri, cancellationToken).ConfigureAwait(false);
        if (!probeResponse.Succeeded)
        {
            return Failed($"Repository probe failed for {metadata.ModuleName} {moduleVersion} against {probeUri.Host}.");
        }

        return Verified($"Repository probe succeeded for {metadata.ModuleName} {moduleVersion} against {probeUri.Host}.");
    }

    private async Task<Uri?> ResolveNuGetPackageProbeUriAsync(string destination, NuGetPackageIdentity identity, CancellationToken cancellationToken, bool requirePublicHttps = false)
    {
        if (!Uri.TryCreate(destination, UriKind.Absolute, out var destinationUri) ||
            (requirePublicHttps && !IsPublicHttpsUri(destinationUri)))
        {
            return null;
        }

        if (destinationUri.Host.Equals("nuget.org", StringComparison.OrdinalIgnoreCase) ||
            destinationUri.Host.EndsWith(".nuget.org", StringComparison.OrdinalIgnoreCase))
        {
            return BuildFlatContainerPackageUri(new Uri("https://api.nuget.org/v3-flatcontainer/"), identity);
        }

        if (destinationUri.AbsolutePath.Contains("/v3-flatcontainer", StringComparison.OrdinalIgnoreCase) ||
            destinationUri.AbsolutePath.Contains("/flatcontainer", StringComparison.OrdinalIgnoreCase))
        {
            return BuildFlatContainerPackageUri(destinationUri, identity);
        }

        if (destinationUri.AbsolutePath.EndsWith("/index.json", StringComparison.OrdinalIgnoreCase) ||
            destinationUri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var packageBaseUri = await ResolvePackageBaseAddressAsync(destinationUri, cancellationToken).ConfigureAwait(false);
            return packageBaseUri is null || (requirePublicHttps && !IsPublicHttpsUri(packageBaseUri))
                ? null : BuildFlatContainerPackageUri(packageBaseUri, identity);
        }

        return null;
    }

    private async Task<Uri?> ResolvePackageBaseAddressAsync(Uri serviceIndexUri, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, serviceIndexUri);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode >= 400)
            {
                return null;
            }

            using var stream = await FrameworkCompatibility.ReadAsStreamAsync(response.Content, cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!document.RootElement.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var resource in resources.EnumerateArray())
            {
                if (!resource.TryGetProperty("@type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var type = typeElement.GetString();
                if (string.IsNullOrWhiteSpace(type) ||
                    !type!.StartsWith("PackageBaseAddress/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!resource.TryGetProperty("@id", out var idElement) || idElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var id = idElement.GetString();
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                if (Uri.TryCreate(serviceIndexUri, id, out var resolved))
                {
                    return resolved;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        return null;
    }

    private async Task<ProbeResponse> SendProbeAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var headRequest = new HttpRequestMessage(HttpMethod.Head, uri);
        try
        {
            using var headResponse = await _httpClient.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (headResponse.IsSuccessStatusCode)
            {
                return new ProbeResponse(true, headResponse.StatusCode);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Fall back to GET.
        }

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, uri);
        try
        {
            using var getResponse = await _httpClient.SendAsync(getRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return new ProbeResponse(getResponse.IsSuccessStatusCode, getResponse.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ProbeResponse.Failed;
        }
    }

    private static Uri BuildFlatContainerPackageUri(Uri baseUri, NuGetPackageIdentity identity)
    {
        var version = NuGetVersion.TryParse(identity.Version, out var parsed) ? parsed.ToNormalizedString() : identity.Version;
        var escapedVersion = Uri.EscapeDataString(version.ToLowerInvariant());
        var builder = new StringBuilder(baseUri.AbsoluteUri.TrimEnd('/'));
        builder.Append('/');
        builder.Append(Uri.EscapeDataString(identity.Id.ToLowerInvariant()));
        builder.Append('/');
        builder.Append(escapedVersion);
        builder.Append('/');
        builder.Append(Uri.EscapeDataString(identity.Id.ToLowerInvariant()));
        builder.Append('.');
        builder.Append(escapedVersion);
        builder.Append(".nupkg");
        return new Uri(builder.ToString(), UriKind.Absolute);
    }

    private static NuGetPackageIdentity? TryReadPackageIdentity(string packagePath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            var nuspecEntry = archive.Entries.FirstOrDefault(entry => entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            if (nuspecEntry is null)
            {
                return null;
            }

            using var stream = nuspecEntry.Open();
            using var reader = new StreamReader(stream);
            var xml = System.Xml.Linq.XDocument.Load(reader);
            var metadata = xml.Root?.Elements().FirstOrDefault(element => element.Name.LocalName.Equals("metadata", StringComparison.OrdinalIgnoreCase));
            var id = metadata?.Elements().FirstOrDefault(element => element.Name.LocalName.Equals("id", StringComparison.OrdinalIgnoreCase))?.Value;
            var version = metadata?.Elements().FirstOrDefault(element => element.Name.LocalName.Equals("version", StringComparison.OrdinalIgnoreCase))?.Value;
            var packageId = id;
            var packageVersion = version;
            return string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(packageVersion)
                ? null
                : new NuGetPackageIdentity(packageId!.Trim(), packageVersion!.Trim());
        }
        catch
        {
            return null;
        }
    }

    private static PublishVerificationResult Verified(string summary)
        => new() { Status = PublishVerificationStatus.Verified, Summary = summary };

    private static PublishVerificationResult Failed(string summary)
        => new() { Status = PublishVerificationStatus.Failed, Summary = summary };

    private static PublishVerificationResult Skipped(string summary)
        => new() { Status = PublishVerificationStatus.Skipped, Summary = summary };

    private static PublishVerificationResult NotVisible(string summary)
        => new() { Status = PublishVerificationStatus.Failed, Retryable = true, Summary = summary };

    internal static bool IsPublicHttpsUri(Uri uri)
        => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 &&
           uri.Query.Length == 0 && uri.Fragment.Length == 0;

    private static NuGetPackageIdentity? ReadRecordedIdentity(PublishVerificationRequest request)
        => !string.IsNullOrWhiteSpace(request.PackageId) && !string.IsNullOrWhiteSpace(request.Version)
            ? new NuGetPackageIdentity(request.PackageId!, request.Version!)
            : null;

    private static PublishVerificationResult ProbeFailed(string target, HttpStatusCode? status)
        => new()
        {
            Status = PublishVerificationStatus.Failed,
            Retryable = status is null or HttpStatusCode.NotFound or HttpStatusCode.RequestTimeout || (int)status.Value is 429 or >= 500,
            Summary = status is { } code
                ? $"{target} is unavailable (HTTP {(int)code})."
                : $"{target} could not be reached."
        };

    private sealed class NuGetPackageIdentity
    {
        public NuGetPackageIdentity(string id, string version)
        {
            Id = id;
            Version = version;
        }

        public string Id { get; }

        public string Version { get; }
    }

    private struct ProbeResponse
    {
        public ProbeResponse(bool succeeded, HttpStatusCode? statusCode)
        {
            Succeeded = succeeded;
            StatusCode = statusCode;
        }

        public bool Succeeded { get; }

        public HttpStatusCode? StatusCode { get; }

        public static ProbeResponse Failed => new(false, null);
    }
}
