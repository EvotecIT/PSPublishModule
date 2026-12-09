using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebGitSyncTask
{
    private static string NormalizeGitRepo(string repo, string baseDir, string? repoBaseUrl, string authType)
    {
        var trimmed = repo.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return trimmed;

        if (trimmed.Contains("://", StringComparison.Ordinal) ||
            trimmed.StartsWith("git@", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains('\\', StringComparison.Ordinal))
            return trimmed;

        if (Path.IsPathRooted(trimmed) ||
            trimmed.StartsWith("./", StringComparison.Ordinal) ||
            trimmed.StartsWith("../", StringComparison.Ordinal) ||
            trimmed.StartsWith("/", StringComparison.Ordinal) ||
            (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':'))
            return trimmed;

        var resolved = ResolvePath(baseDir, trimmed);
        if (!string.IsNullOrWhiteSpace(resolved) &&
            (Directory.Exists(resolved) || File.Exists(resolved)))
            return trimmed;

        var slashCount = 0;
        foreach (var ch in trimmed)
        {
            if (ch == '/')
                slashCount++;
        }

        var shorthandCandidate = slashCount >= 1 &&
                                 !trimmed.StartsWith("/", StringComparison.Ordinal) &&
                                 !trimmed.Contains(" ", StringComparison.Ordinal);
        if (shorthandCandidate)
        {
            if (!string.IsNullOrWhiteSpace(repoBaseUrl))
                return ResolveRepoFromBaseUrl(trimmed, repoBaseUrl, baseDir, authType);

            if (slashCount == 1)
                return ResolveRepoFromBaseUrl(trimmed, repoBaseUrl, baseDir, authType);
        }

        return trimmed;
    }

    private static string ResolveRepoFromBaseUrl(string repoShorthand, string? repoBaseUrl, string baseDir, string authType)
    {
        var withGitSuffix = repoShorthand.EndsWith(".git", StringComparison.OrdinalIgnoreCase)
            ? repoShorthand
            : $"{repoShorthand}.git";
        var effectiveBase = string.IsNullOrWhiteSpace(repoBaseUrl)
            ? "https://github.com"
            : repoBaseUrl.Trim();
        var useSsh = authType.Equals("ssh", StringComparison.OrdinalIgnoreCase);

        if (Uri.TryCreate(effectiveBase, UriKind.Absolute, out var absoluteBaseUri))
        {
            if (absoluteBaseUri.IsFile)
                return BuildRepoPathFromBase(absoluteBaseUri.LocalPath, withGitSuffix, baseDir);

            if (useSsh)
                return BuildSshRepoFromBaseUri(absoluteBaseUri, withGitSuffix);

            if (absoluteBaseUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                absoluteBaseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return $"{effectiveBase.TrimEnd('/')}/{withGitSuffix}";
        }

        if (LooksLikeHostName(effectiveBase))
            return useSsh
                ? BuildSshRepoFromHostString(effectiveBase, withGitSuffix)
                : $"https://{effectiveBase.TrimEnd('/')}/{withGitSuffix}";

        return BuildRepoPathFromBase(effectiveBase, withGitSuffix, baseDir);
    }

    private static string BuildSshRepoFromBaseUri(Uri baseUri, string withGitSuffix)
    {
        var user = string.IsNullOrWhiteSpace(baseUri.UserInfo)
            ? "git"
            : baseUri.UserInfo.Split(':', StringSplitOptions.RemoveEmptyEntries)[0];
        if (string.IsNullOrWhiteSpace(user))
            user = "git";

        var suffix = BuildSshRepoSuffix(baseUri.AbsolutePath, withGitSuffix);
        if (baseUri.IsDefaultPort || baseUri.Port <= 0)
            return $"{user}@{baseUri.Host}:{suffix}";
        return $"ssh://{user}@{baseUri.Host}:{baseUri.Port}/{suffix}";
    }

    private static string BuildSshRepoFromHostString(string baseHost, string withGitSuffix)
    {
        if (!Uri.TryCreate("https://" + baseHost.Trim(), UriKind.Absolute, out var normalized))
            return $"git@{baseHost.TrimEnd('/')}:{withGitSuffix}";

        return BuildSshRepoFromBaseUri(normalized, withGitSuffix);
    }

    private static string BuildSshRepoSuffix(string absolutePath, string withGitSuffix)
    {
        var prefix = (absolutePath ?? string.Empty).Trim('/');
        return string.IsNullOrWhiteSpace(prefix)
            ? withGitSuffix
            : $"{prefix}/{withGitSuffix}";
    }

    private static string BuildRepoPathFromBase(string basePath, string withGitSuffix, string baseDir)
    {
        var resolvedBase = ResolvePath(baseDir, basePath);
        if (string.IsNullOrWhiteSpace(resolvedBase))
            resolvedBase = basePath;
        var normalizedRelative = withGitSuffix
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.Combine(resolvedBase, normalizedRelative));
    }

    private static bool LooksLikeHostName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal) ||
            trimmed.Contains("\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("/", StringComparison.Ordinal) ||
            trimmed.StartsWith(".", StringComparison.Ordinal))
            return false;
        if (trimmed.Contains(" ", StringComparison.Ordinal))
            return false;

        if (!Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var uri))
            return false;
        return !string.IsNullOrWhiteSpace(uri.Host) &&
               uri.Host.Contains(".", StringComparison.Ordinal);
    }

    private static string NormalizeGitAuthType(string? value, int? index)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "auto";

        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "auto" or "default" => "auto",
            "token" or "pat" or "basic" => "token",
            "ssh" => "ssh",
            "none" or "anonymous" or "off" or "disabled" => "none",
            _ => throw new InvalidOperationException(index.HasValue
                ? $"git-sync repos[{index.Value}] has unsupported authType '{value}'. Supported values: auto, token, ssh, none."
                : $"git-sync has unsupported authType '{value}'. Supported values: auto, token, ssh, none.")
        };
    }

    private static string? ResolveGitAuthHeader(string authType, string? token, string? username, int? index)
    {
        if (authType.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            authType.Equals("ssh", StringComparison.OrdinalIgnoreCase))
            return null;

        if (authType.Equals("token", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException(index.HasValue
                ? $"git-sync repos[{index.Value}] authType 'token' requires token/tokenEnv."
                : "git-sync authType 'token' requires token/tokenEnv.");
        }

        return BuildGitAuthHeader(token, username);
    }

    private static string? BuildGitAuthHeader(string? token, string? username)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;

        var user = string.IsNullOrWhiteSpace(username) ? "x-access-token" : username.Trim();
        var raw = $"{user}:{token.Trim()}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }
}
