using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PowerForge.Web;
using Xunit;

namespace PowerForge.Tests;

public sealed class WebLinkServiceTests
{
    [Fact]
    public void Validate_DetectsDuplicateRedirectsAndExternalTargets()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "first",
                    SourcePath = "/old/",
                    TargetUrl = "/new/",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "second",
                    SourcePath = "/old",
                    TargetUrl = "https://example.com/new",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.False(result.Success);
        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE");
        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.TARGET_EXTERNAL");
    }

    [Fact]
    public void Validate_DetectsShortHostDuplicateRoutes()
    {
        var dataSet = new WebLinkDataSet
        {
            Hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["short"] = "evo.yt"
            },
            Shortlinks = new[]
            {
                new LinkShortlinkRule
                {
                    Slug = "docs",
                    Host = "evo.yt",
                    TargetUrl = "https://docs.example.test",
                    Owner = "evotec",
                    AllowExternal = true
                },
                new LinkShortlinkRule
                {
                    Slug = "docs",
                    Host = "evo.yt",
                    PathPrefix = "/",
                    TargetUrl = "https://docs-alt.example.test",
                    Owner = "evotec",
                    AllowExternal = true
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.False(result.Success);
        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.SHORTLINK.DUPLICATE");
    }

    [Fact]
    public void ValidateShortlinks_TreatsWildcardAndEmptyHostsAsSameScope()
    {
        var dataSet = new WebLinkDataSet
        {
            Shortlinks = new[]
            {
                new LinkShortlinkRule
                {
                    Slug = "docs",
                    TargetUrl = "/docs/",
                    Owner = "evotec"
                },
                new LinkShortlinkRule
                {
                    Host = "*",
                    Slug = "docs",
                    TargetUrl = "/docs-v2/",
                    Owner = "evotec"
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.False(result.Success);
        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.SHORTLINK.DUPLICATE");
    }

    [Fact]
    public void ValidateRedirectGraph_KeepsHostScopedChainsSeparate()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "en-old",
                    SourceHost = "evotec.xyz",
                    SourcePath = "/old",
                    TargetUrl = "/new",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "pl-new",
                    SourceHost = "evotec.pl",
                    SourcePath = "/new",
                    TargetUrl = "/old",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.LOOP");
        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.CHAIN");
    }

    [Fact]
    public void ValidateRedirects_TreatsWildcardAndEmptyHostsAsSameScope()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "global-empty",
                    SourcePath = "/old",
                    TargetUrl = "/new",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "global-wildcard",
                    SourceHost = "*",
                    SourcePath = "/old",
                    TargetUrl = "/other",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE");
    }

    [Fact]
    public void ValidateRedirects_TreatsExactSourceQueryAsQueryRuleForDuplicates()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "exact-query",
                    SourcePath = "/",
                    SourceQuery = "p=123",
                    MatchType = LinkRedirectMatchType.Exact,
                    TargetUrl = "/post-a",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "query",
                    SourcePath = "/",
                    SourceQuery = "p=123",
                    MatchType = LinkRedirectMatchType.Query,
                    TargetUrl = "/post-b",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE");
    }

    [Fact]
    public void ValidateRedirects_PreservesTargetQueryWhenComparingDuplicates()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "promo-a",
                    SourcePath = "/promo",
                    TargetUrl = "/landing?src=a",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "promo-b",
                    SourcePath = "/promo",
                    TargetUrl = "/landing?src=b",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE");
        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE_SAME_TARGET");
    }

    [Fact]
    public void ValidateRedirects_PreservesSourceQueryCaseInKeys()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "upper",
                    SourcePath = "/promo",
                    SourceQuery = "Token=A",
                    MatchType = LinkRedirectMatchType.Query,
                    TargetUrl = "/landing-a",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "lower",
                    SourcePath = "/promo",
                    SourceQuery = "Token=a",
                    MatchType = LinkRedirectMatchType.Query,
                    TargetUrl = "/landing-b",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE");
    }

    [Fact]
    public void ValidateRedirects_KeepsRegexSourcePatternsIntactInKeys()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "regex-query-char",
                    SourcePath = "^foo?bar$",
                    MatchType = LinkRedirectMatchType.Regex,
                    TargetUrl = "/first",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "regex-fragment-char",
                    SourcePath = "^foo#bar$",
                    MatchType = LinkRedirectMatchType.Regex,
                    TargetUrl = "/second",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE");
    }

    [Fact]
    public void ValidateRedirects_RejectsProtocolRelativeTargets()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "protocol-relative",
                    SourcePath = "/old",
                    TargetUrl = "//attacker.example/path",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.TARGET_INVALID");
    }

    [Fact]
    public void ValidateRedirects_TreatsSameHostAbsoluteTargetAsInternal()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "same-host",
                    SourceHost = "example.com",
                    SourcePath = "/old",
                    TargetUrl = "https://example.com/new",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.TARGET_EXTERNAL");
    }

    [Fact]
    public void ValidateRedirectGraph_DoesNotTreatQueryOrSlashCanonicalRulesAsLoops()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "post-id",
                    SourcePath = "/",
                    SourceQuery = "p=123",
                    MatchType = LinkRedirectMatchType.Query,
                    TargetUrl = "/blog/current/",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "root-slash",
                    SourcePath = "/blog/current",
                    TargetUrl = "/blog/current/",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.LOOP");
        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.CHAIN");
    }

    [Fact]
    public void ValidateRedirectGraph_DetectsLoopsThroughTargetQuery()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "a",
                    SourcePath = "/a",
                    TargetUrl = "/b?x=1",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "b-query",
                    SourcePath = "/b",
                    SourceQuery = "x=1",
                    MatchType = LinkRedirectMatchType.Query,
                    TargetUrl = "/a",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.LOOP");
    }

    [Fact]
    public void ValidateRedirectGraph_DetectsLoopsThroughQuerylessExactNextHop()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "a",
                    SourcePath = "/a",
                    TargetUrl = "/b?x=1",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "b",
                    SourcePath = "/b",
                    TargetUrl = "/a",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.LOOP");
    }

    [Fact]
    public void ValidateRedirectGraph_DetectsDirectSelfRedirects()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "self",
                    SourcePath = "/a",
                    TargetUrl = "/a",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.LOOP");
    }

    [Fact]
    public void ValidateRedirectGraph_DetectsLoopsThroughSameHostAbsoluteTargets()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "a",
                    SourceHost = "example.com",
                    SourcePath = "/a",
                    TargetUrl = "https://example.com/b",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "b",
                    SourceHost = "example.com",
                    SourcePath = "/b",
                    TargetUrl = "/a",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.LOOP");
    }

    [Fact]
    public void ValidateRedirectGraph_DetectsWildcardLoopsThroughHostScopedEdges()
    {
        var dataSet = new WebLinkDataSet
        {
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "wildcard-a",
                    SourcePath = "/a",
                    TargetUrl = "/b",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "host-b",
                    SourceHost = "example.com",
                    SourcePath = "/b",
                    TargetUrl = "/a",
                    Status = 301
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.LOOP");
    }

    [Fact]
    public void ExportApache_EmitsHostScopedRedirectsAndShortlinks()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var dataSet = new WebLinkDataSet
            {
                Redirects = new[]
                {
                    new LinkRedirectRule
                    {
                        Id = "legacy",
                        SourceHost = "evotec.pl",
                        SourcePath = "/stary/",
                        TargetUrl = "/nowy/",
                        Status = 301
                    },
                    new LinkRedirectRule
                    {
                        Id = "old-post-id",
                        SourcePath = "/",
                        SourceQuery = "p=123",
                        MatchType = LinkRedirectMatchType.Query,
                        TargetUrl = "/blog/current/",
                        Status = 301
                    }
                },
                Shortlinks = new[]
                {
                    new LinkShortlinkRule
                    {
                        Slug = "discord",
                        Host = "evo.yt",
                        TargetUrl = "https://discord.gg/example",
                        Status = 302,
                        Owner = "evotec",
                        AllowExternal = true
                    }
                }
            };

            var result = WebLinkService.ExportApache(dataSet, new WebLinkApacheExportOptions
            {
                OutputPath = outPath,
                IncludeErrorDocument404 = true,
                Hosts = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["short"] = "evo.yt"
                }
            });

            Assert.Equal(3, result.RuleCount);
            var apache = File.ReadAllText(outPath);
            Assert.Contains("ErrorDocument 404 /404.html", apache, StringComparison.Ordinal);
            Assert.Contains("RewriteCond %{REQUEST_URI} !^/(?:\\.well-known/acme-challenge(?:/|$)|_powerforge/deployment\\.json$) [NC]", apache, StringComparison.Ordinal);
            Assert.DoesNotContain("RewriteRule ^ - [END]", apache, StringComparison.Ordinal);
            Assert.Equal(
                apache.Split("RewriteCond %{REQUEST_URI} !", StringSplitOptions.None).Length - 1,
                apache.Split('\n').Count(static line => line.StartsWith("RewriteRule ", StringComparison.Ordinal)));
            Assert.Contains("RewriteCond %{HTTP_HOST} ^(www\\.)?evotec\\.pl$ [NC]", apache, StringComparison.Ordinal);
            Assert.Contains("RewriteRule ^/?stary/?$ /nowy/ [R=301,L,QSD]", apache, StringComparison.Ordinal);
            Assert.Contains("RewriteCond %{QUERY_STRING} (^|&)p=123(&|$)", apache, StringComparison.Ordinal);
            Assert.Contains("RewriteCond %{HTTP_HOST} ^(www\\.)?evo\\.yt$ [NC]", apache, StringComparison.Ordinal);
            Assert.Contains("RewriteRule ^/?discord/?$ https://discord.gg/example [R=302,L,QSD]", apache, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_EmitsIndexedMapForFiftyThousandExactShortlinks()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-scale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var mapPath = Path.Combine(root, "shortlinks.txt");
            var shortlinks = Enumerable.Range(1, 50_000)
                .Select(index => new LinkShortlinkRule
                {
                    Slug = $"scale-{index:D5}",
                    Host = "evo.yt",
                    TargetUrl = $"https://example.test/items/{index}",
                    Status = index % 2 == 0 ? 302 : 307,
                    Owner = "scale-test",
                    AllowExternal = true
                })
                .ToArray();

            var result = WebLinkService.ExportApache(new WebLinkDataSet { Shortlinks = shortlinks }, new WebLinkApacheExportOptions
            {
                OutputPath = outPath,
                ShortlinkMapOutputPath = mapPath,
                ShortlinkMapRuntimePath = "/var/lib/evotec-share/publisher/maps/current/shortlinks.map",
                Hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["short"] = "evo.yt" }
            });

            Assert.Equal(50_000, result.RuleCount);
            Assert.Equal(50_000, result.ShortlinkMapEntryCount);
            Assert.Equal(Path.GetFullPath(mapPath), result.ShortlinkMapOutputPath);
            var apache = File.ReadAllText(outPath);
            Assert.Contains("RewriteMap powerforge_shortlinks \"dbm:/var/lib/evotec-share/publisher/maps/current/shortlinks.map\"", apache, StringComparison.Ordinal);
            Assert.Equal(2, apache.Split('\n').Count(static line => line.StartsWith("RewriteRule ", StringComparison.Ordinal)));
            Assert.DoesNotContain("RewriteRule ^/?scale-", apache, StringComparison.Ordinal);
            var mapLines = File.ReadAllLines(mapPath);
            Assert.Equal(50_000, mapLines.Length);
            Assert.Contains("302:evo.yt:scale-50000 https://example.test/items/50000", mapLines);
            Assert.Contains("307:evo.yt:scale-00001 https://example.test/items/1", mapLines);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_IndexesFiftyThousandNonOverlappingPrecedingRedirects()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-overlap-scale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var mapPath = Path.Combine(root, "shortlinks.txt");
            var redirects = Enumerable.Range(1, 50_000)
                .Select(index => new LinkRedirectRule
                {
                    Id = $"legacy-{index:D5}",
                    SourceHost = "evo.yt",
                    SourcePath = $"/legacy-{index:D5}",
                    TargetUrl = $"https://legacy.example.test/items/{index}",
                    Status = 301,
                    Priority = 2_000,
                    AllowExternal = true
                })
                .ToArray();
            var shortlinks = Enumerable.Range(1, 50_000)
                .Select(index => new LinkShortlinkRule
                {
                    Slug = $"current-{index:D5}",
                    Host = "evo.yt",
                    TargetUrl = $"https://current.example.test/items/{index}",
                    Status = 302,
                    Owner = "scale-test",
                    AllowExternal = true
                })
                .ToArray();

            var result = WebLinkService.ExportApache(new WebLinkDataSet
            {
                Redirects = redirects,
                Shortlinks = shortlinks
            }, new WebLinkApacheExportOptions
            {
                OutputPath = outPath,
                ShortlinkMapOutputPath = mapPath,
                ShortlinkMapRuntimePath = "/var/lib/evotec-share/publisher/maps/current/shortlinks.map",
                Hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["short"] = "evo.yt" }
            });

            Assert.Equal(100_000, result.RuleCount);
            Assert.Equal(50_000, result.ShortlinkMapEntryCount);
            Assert.Equal(50_000, File.ReadLines(mapPath).Count());
            var apache = File.ReadAllText(outPath);
            Assert.Contains("RewriteRule ^/?legacy-00001/?$", apache, StringComparison.Ordinal);
            Assert.DoesNotContain("RewriteRule ^/?current-", apache, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_IndexedOverlapPreservesHostWildcardPrefixAndRegexPriority()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-overlap-semantics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var mapPath = Path.Combine(root, "shortlinks.txt");
            var result = WebLinkService.ExportApache(new WebLinkDataSet
            {
                Redirects =
                [
                    new LinkRedirectRule
                    {
                        Id = "host-exact",
                        SourceHost = "www.evo.yt",
                        SourcePath = "/go/reserved",
                        TargetUrl = "/exact-wins",
                        Status = 301,
                        Priority = 2_000
                    },
                    new LinkRedirectRule
                    {
                        Id = "global-prefix",
                        SourceHost = "*",
                        SourcePath = "/go/global",
                        MatchType = LinkRedirectMatchType.Prefix,
                        TargetUrl = "/prefix-wins/{path}",
                        Status = 301,
                        Priority = 2_000
                    },
                    new LinkRedirectRule
                    {
                        Id = "host-regex",
                        SourceHost = "regex.example.test",
                        SourcePath = "^/legacy-[0-9]+$",
                        MatchType = LinkRedirectMatchType.Regex,
                        TargetUrl = "/regex-wins",
                        Status = 301,
                        Priority = 2_000
                    }
                ],
                Shortlinks =
                [
                    new LinkShortlinkRule { Slug = "reserved", Host = "evo.yt", TargetUrl = "/short-exact", Status = 302 },
                    new LinkShortlinkRule { Slug = "global/child", Host = "elsewhere.test", TargetUrl = "/short-prefix", Status = 302 },
                    new LinkShortlinkRule { Slug = "unrelated", Host = "regex.example.test", TargetUrl = "/short-regex", Status = 302 },
                    new LinkShortlinkRule { Slug = "safe", Host = "evo.yt", TargetUrl = "/short-safe", Status = 302 }
                ]
            }, new WebLinkApacheExportOptions
            {
                OutputPath = Path.Combine(root, "links.conf"),
                ShortlinkMapOutputPath = mapPath,
                ShortlinkMapRuntimePath = "/var/lib/powerforge/maps/shortlinks.map"
            });

            Assert.Equal(7, result.RuleCount);
            Assert.Equal(
                ["302:evo.yt:go/safe /short-safe"],
                File.ReadAllLines(mapPath));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_RequiresBothIndexedMapPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var exception = Assert.Throws<InvalidOperationException>(() => WebLinkService.ExportApache(
                new WebLinkDataSet(),
                new WebLinkApacheExportOptions
                {
                    OutputPath = Path.Combine(root, "links.conf"),
                    ShortlinkMapOutputPath = Path.Combine(root, "shortlinks.txt")
                }));
            Assert.Contains("both output and runtime paths", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_RejectsSharedConfigurationAndMapOutputPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-collision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var configurationPath = Path.Combine(root, "Shared.out");
            var mapPath = Path.Combine(root, "shared.out");
            var exception = Assert.Throws<InvalidOperationException>(() => WebLinkService.ExportApache(
                new WebLinkDataSet(),
                new WebLinkApacheExportOptions
                {
                    OutputPath = configurationPath,
                    ShortlinkMapOutputPath = mapPath,
                    ShortlinkMapRuntimePath = "/var/lib/powerforge/maps/shortlinks.map"
                }));
            Assert.Contains("different paths", exception.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(configurationPath));
            Assert.False(File.Exists(mapPath));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_KeepsMapUnsafeShortlinkOnOrdinaryRulePath()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-fallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var mapPath = Path.Combine(root, "shortlinks.txt");
            var result = WebLinkService.ExportApache(new WebLinkDataSet
            {
                Shortlinks =
                [
                    new LinkShortlinkRule
                    {
                        Slug = "campaign:v2",
                        Host = "evo.yt",
                        TargetUrl = "https://example.test/campaign-v2",
                        Status = 302,
                        Owner = "test",
                        AllowExternal = true
                    }
                ]
            }, new WebLinkApacheExportOptions
            {
                OutputPath = outPath,
                ShortlinkMapOutputPath = mapPath,
                ShortlinkMapRuntimePath = "/var/lib/powerforge/maps/shortlinks.map",
                Hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["short"] = "evo.yt" }
            });

            Assert.Equal(0, result.ShortlinkMapEntryCount);
            Assert.Empty(File.ReadAllText(mapPath));
            Assert.Contains("RewriteRule ^/?campaign:v2/?$ https://example.test/campaign-v2 [R=302,L,QSD]", File.ReadAllText(outPath), StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_KeepsShortlinkOnOrdinaryPathBehindHigherPriorityOverlap()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-priority-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var mapPath = Path.Combine(root, "shortlinks.txt");
            var result = WebLinkService.ExportApache(new WebLinkDataSet
            {
                Redirects =
                [
                    new LinkRedirectRule
                    {
                        Id = "priority-prefix",
                        SourceHost = "evo.yt",
                        SourcePath = "/docs",
                        MatchType = LinkRedirectMatchType.Prefix,
                        TargetUrl = "https://priority.example.test/{path}",
                        Status = 302,
                        Priority = 2_000,
                        AllowExternal = true
                    }
                ],
                Shortlinks =
                [
                    new LinkShortlinkRule
                    {
                        Slug = "docs/guide",
                        Host = "evo.yt",
                        TargetUrl = "https://shortlink.example.test/guide",
                        Status = 302,
                        Owner = "test",
                        AllowExternal = true
                    }
                ]
            }, new WebLinkApacheExportOptions
            {
                OutputPath = outPath,
                ShortlinkMapOutputPath = mapPath,
                ShortlinkMapRuntimePath = "/var/lib/powerforge/maps/shortlinks.map",
                Hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["short"] = "evo.yt" }
            });

            Assert.Equal(0, result.ShortlinkMapEntryCount);
            Assert.Empty(File.ReadAllText(mapPath));
            var apache = File.ReadAllText(outPath);
            var prefixPosition = apache.IndexOf("RewriteRule ^/?docs(?:/(.*))?$", StringComparison.Ordinal);
            var shortlinkPosition = apache.IndexOf("RewriteRule ^/?docs/guide/?$", StringComparison.Ordinal);
            Assert.True(prefixPosition >= 0 && shortlinkPosition > prefixPosition);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_WritesEmptyIndexedMapForEmptyCatalog()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-map-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var mapPath = Path.Combine(root, "shortlinks.txt");
            var result = WebLinkService.ExportApache(new WebLinkDataSet(), new WebLinkApacheExportOptions
            {
                OutputPath = outPath,
                ShortlinkMapOutputPath = mapPath,
                ShortlinkMapRuntimePath = "/var/lib/evotec-share/publisher/maps/current/shortlinks.map"
            });

            Assert.Equal(0, result.ShortlinkMapEntryCount);
            Assert.Equal(Path.GetFullPath(mapPath), result.ShortlinkMapOutputPath);
            Assert.Empty(File.ReadAllText(mapPath));
            Assert.DoesNotContain("RewriteMap powerforge_shortlinks", File.ReadAllText(outPath), StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_EscapesExactSourceRegexCharacters()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-export-escape-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var dataSet = new WebLinkDataSet
            {
                Redirects = new[]
                {
                    new LinkRedirectRule
                    {
                        Id = "dotted",
                        SourcePath = "/foo.bar/",
                        TargetUrl = "/new/",
                        Status = 301
                    }
                }
            };

            WebLinkService.ExportApache(dataSet, new WebLinkApacheExportOptions
            {
                OutputPath = outPath
            });

            var apache = File.ReadAllText(outPath);
            Assert.Contains(@"RewriteRule ^/?foo\.bar/?$ /new/ [R=301,L,QSD]", apache, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_RejectsUnsafeTargetSubstitutions()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-export-unsafe-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var dataSet = new WebLinkDataSet
            {
                Redirects = new[]
                {
                    new LinkRedirectRule
                    {
                        Id = "unsafe-target",
                        SourcePath = "/old/",
                        TargetUrl = "/new path/",
                        Status = 301
                    }
                }
            };

            var ex = Assert.Throws<InvalidOperationException>(() => WebLinkService.ExportApache(dataSet, new WebLinkApacheExportOptions
            {
                OutputPath = outPath
            }));

            Assert.Contains("URL-encoded", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_EmitsGoneRulesForPrefixAndRegexWithoutTarget()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-export-gone-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var dataSet = new WebLinkDataSet
            {
                Redirects = new[]
                {
                    new LinkRedirectRule
                    {
                        Id = "gone-prefix",
                        SourcePath = "/gone/*",
                        MatchType = LinkRedirectMatchType.Prefix,
                        Status = 410
                    },
                    new LinkRedirectRule
                    {
                        Id = "gone-regex",
                        SourcePath = "/legacy/.*",
                        MatchType = LinkRedirectMatchType.Regex,
                        Status = 410
                    },
                    new LinkRedirectRule
                    {
                        Id = "gone-bare-regex",
                        SourcePath = "download\\/.*\\/feed\\/",
                        MatchType = LinkRedirectMatchType.Regex,
                        Status = 410
                    }
                }
            };

            WebLinkService.ExportApache(dataSet, new WebLinkApacheExportOptions
            {
                OutputPath = outPath
            });

            var apache = File.ReadAllText(outPath);
            Assert.Contains("RewriteRule ^/?gone", apache, StringComparison.Ordinal);
            Assert.Contains("RewriteRule ^/?legacy/.* - [G,L]", apache, StringComparison.Ordinal);
            Assert.Contains("RewriteRule ^/?download\\/.*\\/feed\\/ - [G,L]", apache, StringComparison.Ordinal);
            Assert.Equal(3, CountOccurrences(apache, "[G,L]"));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_StripsLeadingSlashAfterRegexAnchor()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-export-regex-anchor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var dataSet = new WebLinkDataSet
            {
                Redirects = new[]
                {
                    new LinkRedirectRule
                    {
                        Id = "anchored-regex",
                        SourcePath = "^/legacy/(.*)$",
                        MatchType = LinkRedirectMatchType.Regex,
                        TargetUrl = "/archive/{path}",
                        Status = 301
                    }
                }
            };

            WebLinkService.ExportApache(dataSet, new WebLinkApacheExportOptions
            {
                OutputPath = outPath
            });

            var apache = File.ReadAllText(outPath);
            Assert.Contains("RewriteRule ^/?legacy/(.*)$ /archive/$1 [R=301,L,QSD]", apache, StringComparison.Ordinal);
            Assert.DoesNotContain("RewriteRule ^/legacy", apache, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExportApache_InsertsShortlinkUtmBeforeFragment()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-export-utm-fragment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var dataSet = new WebLinkDataSet
            {
                Shortlinks = new[]
                {
                    new LinkShortlinkRule
                    {
                        Slug = "promo",
                        TargetUrl = "https://example.test/landing#cta",
                        Utm = "utm_source=short",
                        Status = 302,
                        Owner = "evotec",
                        AllowExternal = true
                    }
                }
            };

            WebLinkService.ExportApache(dataSet, new WebLinkApacheExportOptions
            {
                OutputPath = outPath
            });

            var apache = File.ReadAllText(outPath);
            Assert.Contains("https://example.test/landing?utm_source=short#cta", apache, StringComparison.Ordinal);
            Assert.DoesNotContain("https://example.test/landing#cta?utm_source=short", apache, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ImportPrettyLinks_MergesExistingShortlinksAndPreservesImportedHits()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var csvPath = Path.Combine(root, "pretty-links.csv");
            var outPath = Path.Combine(root, "shortlinks.json");
            File.WriteAllText(csvPath,
                """
                id,name,slug,url,clicks
                7,Discord,discord,https://discord.gg/example,42
                8,Docs,/go/docs,https://docs.example.test,12
                9,Google,google,https://google.example.test,3
                """);
            File.WriteAllText(outPath,
                """
                {
                  "shortlinks": [
                    {
                      "slug": "manual",
                      "targetUrl": "https://example.test",
                      "owner": "evotec",
                      "allowExternal": true
                    }
                  ]
                }
                """);

            var result = WebLinkService.ImportPrettyLinks(new WebLinkShortlinkImportOptions
            {
                SourcePath = csvPath,
                OutputPath = outPath,
                Host = "evo.yt",
                PathPrefix = "/go",
                Owner = "evotec",
                Tags = new[] { "imported" }
            });

            Assert.Equal(1, result.ExistingCount);
            Assert.Equal(3, result.ImportedCount);
            Assert.Equal(4, result.WrittenCount);

            var loaded = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinksPath = outPath
            });
            var discord = Assert.Single(loaded.Shortlinks, item => item.Slug == "discord");
            Assert.Equal("evo.yt", discord.Host);
            Assert.Equal("/go", discord.PathPrefix);
            Assert.Equal(42, discord.ImportedHits);
            Assert.Equal("imported-pretty-links", discord.Source);
            Assert.Contains("imported", discord.Tags);
            Assert.Contains(loaded.Shortlinks, item => item.Slug == "google" && item.PathPrefix == "/go");
            Assert.DoesNotContain(loaded.Shortlinks, item => item.Slug == "ogle");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ImportPrettyLinks_NormalizesPrefixWhenMergingExistingShortlinks()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-import-prefix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var csvPath = Path.Combine(root, "pretty-links.csv");
            var outPath = Path.Combine(root, "shortlinks.json");
            File.WriteAllText(csvPath,
                """
                id,name,slug,url,clicks
                8,Docs,/go/docs,https://docs-new.example.test,12
                """);
            File.WriteAllText(outPath,
                """
                {
                  "shortlinks": [
                    {
                      "host": "evo.yt",
                      "pathPrefix": "/go/",
                      "slug": "docs",
                      "targetUrl": "https://docs.example.test",
                      "owner": "evotec",
                      "allowExternal": true
                    }
                  ]
                }
                """);

            var result = WebLinkService.ImportPrettyLinks(new WebLinkShortlinkImportOptions
            {
                SourcePath = csvPath,
                OutputPath = outPath,
                Host = "evo.yt",
                PathPrefix = "go",
                Owner = "evotec"
            });

            Assert.Equal(1, result.ExistingCount);
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(1, result.WrittenCount);
            Assert.Equal(1, result.SkippedDuplicateCount);

            var loaded = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinksPath = outPath
            });
            var docs = Assert.Single(loaded.Shortlinks, item => item.Slug == "docs");
            Assert.Equal("https://docs.example.test", docs.TargetUrl);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ImportPrettyLinks_TreatsWildcardAndHostlessShortlinkMergeKeysAsSameScope()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-import-wildcard-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var csvPath = Path.Combine(root, "pretty-links.csv");
            var outPath = Path.Combine(root, "shortlinks.json");
            File.WriteAllText(csvPath,
                """
                id,name,slug,url,clicks
                8,Docs,/go/docs,https://docs-new.example.test,12
                """);
            File.WriteAllText(outPath,
                """
                {
                  "shortlinks": [
                    {
                      "host": "*",
                      "pathPrefix": "/go",
                      "slug": "docs",
                      "targetUrl": "https://docs.example.test",
                      "owner": "evotec",
                      "allowExternal": true
                    }
                  ]
                }
                """);

            var result = WebLinkService.ImportPrettyLinks(new WebLinkShortlinkImportOptions
            {
                SourcePath = csvPath,
                OutputPath = outPath,
                PathPrefix = "/go",
                Owner = "evotec"
            });

            Assert.Equal(1, result.ExistingCount);
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(1, result.WrittenCount);
            Assert.Equal(1, result.SkippedDuplicateCount);

            var loaded = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinksPath = outPath
            });
            var docs = Assert.Single(loaded.Shortlinks, item => item.Slug == "docs");
            Assert.Equal("*", docs.Host);
            Assert.Equal("https://docs.example.test", docs.TargetUrl);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ImportPrettyLinks_TreatsImplicitPrefixAsGoForNonShortHosts()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-import-implicit-prefix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var csvPath = Path.Combine(root, "pretty-links.csv");
            var outPath = Path.Combine(root, "shortlinks.json");
            File.WriteAllText(csvPath,
                """
                id,name,slug,url,clicks
                8,Docs,/go/docs,https://docs-new.example.test,12
                """);
            File.WriteAllText(outPath,
                """
                {
                  "shortlinks": [
                    {
                      "host": "evotec.xyz",
                      "slug": "docs",
                      "targetUrl": "https://docs.example.test",
                      "owner": "evotec",
                      "allowExternal": true
                    }
                  ]
                }
                """);

            var result = WebLinkService.ImportPrettyLinks(new WebLinkShortlinkImportOptions
            {
                SourcePath = csvPath,
                OutputPath = outPath,
                Host = "evotec.xyz",
                ShortHost = "evo.yt",
                Owner = "evotec"
            });

            Assert.Equal(1, result.ExistingCount);
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(1, result.WrittenCount);
            Assert.Equal(1, result.SkippedDuplicateCount);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ImportPrettyLinks_SlugifiesToValidatorSafeAscii()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-import-ascii-slug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var csvPath = Path.Combine(root, "pretty-links.csv");
            var outPath = Path.Combine(root, "shortlinks.json");
            File.WriteAllText(csvPath,
                """
                id,name,slug,url,clicks
                9,Cafe,café-2026,https://cafe.example.test,5
                """);

            WebLinkService.ImportPrettyLinks(new WebLinkShortlinkImportOptions
            {
                SourcePath = csvPath,
                OutputPath = outPath,
                Host = "evo.yt",
                ShortHost = "evo.yt",
                Owner = "evotec"
            });

            var loaded = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinksPath = outPath,
                Hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["short"] = "evo.yt"
                }
            });

            var shortlink = Assert.Single(loaded.Shortlinks);
            Assert.Equal("caf-2026", shortlink.Slug);
            Assert.True(WebLinkService.Validate(loaded).Success);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Generate404Report_SuggestsGeneratedRoutesFromApacheLog()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-404-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            Directory.CreateDirectory(Path.Combine(root, "_site", "docs", "install"));
            File.WriteAllText(Path.Combine(root, "_site", "docs", "install", "index.html"), "<html>install</html>");
            File.WriteAllText(Path.Combine(root, "_site", "404.html"), "<html>404</html>");
            var logPath = Path.Combine(root, "access.log");
            File.WriteAllText(logPath,
                """
                127.0.0.1 - - [01/Jan/2026:00:00:00 +0000] "GET /docs/instal HTTP/1.1" 404 123 "-" "test"
                127.0.0.1 - - [01/Jan/2026:00:00:01 +0000] "GET /assets/missing.png HTTP/1.1" 404 123 "-" "test"
                """);

            var result = WebLinkService.Generate404Report(new WebLink404ReportOptions
            {
                SiteRoot = Path.Combine(root, "_site"),
                SourcePath = logPath
            });

            Assert.Equal(1, result.ObservationCount);
            var suggestion = Assert.Single(result.Suggestions);
            Assert.Equal("/docs/instal", suggestion.Path);
            Assert.Contains(suggestion.Suggestions, item => item.TargetPath == "/docs/install/");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Generate404Report_DoesNotSuggestRootForUnrelatedMissingPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-404-root-score-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            Directory.CreateDirectory(Path.Combine(root, "_site"));
            File.WriteAllText(Path.Combine(root, "_site", "index.html"), "<html>home</html>");
            var logPath = Path.Combine(root, "404.csv");
            File.WriteAllText(logPath,
                """
                path,count,status
                /wp-login.php,4,404
                """);

            var result = WebLinkService.Generate404Report(new WebLink404ReportOptions
            {
                SiteRoot = Path.Combine(root, "_site"),
                SourcePath = logPath,
                MinimumScore = 0.8
            });

            var suggestion = Assert.Single(result.Suggestions);
            Assert.Empty(suggestion.Suggestions);
            Assert.Equal(0, result.SuggestedObservationCount);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Generate404Report_HonorsIgnored404Rules()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-404-ignore-filter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            Directory.CreateDirectory(Path.Combine(root, "_site", "docs", "install"));
            File.WriteAllText(Path.Combine(root, "_site", "docs", "install", "index.html"), "<html>install</html>");
            var logPath = Path.Combine(root, "access.log");
            File.WriteAllText(logPath,
                """
                127.0.0.1 - - [01/Jan/2026:00:00:00 +0000] "GET /docs/instal HTTP/1.1" 404 123 "-" "test"
                127.0.0.1 - - [01/Jan/2026:00:00:01 +0000] "GET /scanner/probe HTTP/1.1" 404 123 "-" "test"
                """);
            var ignoredPath = Path.Combine(root, "ignored-404.json");
            File.WriteAllText(ignoredPath,
                """
                {
                  "ignored404": [
                    { "path": "/scanner/*", "reason": "scanner noise" }
                  ]
                }
                """);

            var result = WebLinkService.Generate404Report(new WebLink404ReportOptions
            {
                SiteRoot = Path.Combine(root, "_site"),
                SourcePath = logPath,
                Ignored404Path = ignoredPath
            });

            Assert.Equal(1, result.ObservationCount);
            Assert.Equal(1, result.IgnoredObservationCount);
            Assert.DoesNotContain(result.Suggestions, item => item.Path == "/scanner/probe");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Generate404Report_AllowsMissingSourceWhenConfigured()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-404-missing-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            Directory.CreateDirectory(Path.Combine(root, "_site"));
            File.WriteAllText(Path.Combine(root, "_site", "index.html"), "<html>home</html>");

            var result = WebLinkService.Generate404Report(new WebLink404ReportOptions
            {
                SiteRoot = Path.Combine(root, "_site"),
                SourcePath = Path.Combine(root, "missing.log"),
                AllowMissingSource = true
            });

            Assert.Equal(0, result.ObservationCount);
            Assert.Equal(0, result.SuggestedObservationCount);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Promote404Suggestions_WritesDisabledRedirectCandidates()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-promote-404-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var reportPath = Path.Combine(root, "404-suggestions.json");
            var redirectsPath = Path.Combine(root, "data", "links", "redirects.json");
            var report = new WebLink404ReportResult
            {
                SourcePath = Path.Combine(root, "access.log"),
                Suggestions = new[]
                {
                    new WebLink404Suggestion
                    {
                        Path = "/docs/instal",
                        Host = "evotec.xyz",
                        Count = 4,
                        Suggestions = new[]
                        {
                            new WebLink404RouteSuggestion
                            {
                                TargetPath = "/docs/install/",
                                Score = 0.9d
                            }
                        }
                    }
                }
            };
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report));

            var result = WebLinkService.Promote404Suggestions(new WebLink404PromoteOptions
            {
                SourcePath = reportPath,
                OutputPath = redirectsPath
            });

            Assert.Equal(1, result.CandidateCount);
            Assert.Equal(1, result.WrittenCount);

            var loaded = WebLinkService.Load(new WebLinkLoadOptions
            {
                RedirectsPath = redirectsPath
            });
            var redirect = Assert.Single(loaded.Redirects);
            Assert.False(redirect.Enabled);
            Assert.Equal("evotec.xyz", redirect.SourceHost);
            Assert.Equal("/docs/instal", redirect.SourcePath);
            Assert.Equal("/docs/install/", redirect.TargetUrl);
            Assert.Equal("404-promoted", redirect.Source);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Ignore404Suggestions_WritesIgnoredRulesForSelectedPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-ignore-404-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var reportPath = Path.Combine(root, "404-suggestions.json");
            var ignoredPath = Path.Combine(root, "data", "links", "ignored-404.json");
            var report = new WebLink404ReportResult
            {
                Suggestions = new[]
                {
                    new WebLink404Suggestion
                    {
                        Path = "/wp-login.php",
                        Count = 5
                    },
                    new WebLink404Suggestion
                    {
                        Path = "/docs/instal",
                        Count = 2,
                        Suggestions = new[]
                        {
                            new WebLink404RouteSuggestion { TargetPath = "/docs/install/", Score = 0.9d }
                        }
                    }
                }
            };
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report));

            var result = WebLinkService.Ignore404Suggestions(new WebLink404IgnoreOptions
            {
                SourcePath = reportPath,
                OutputPath = ignoredPath,
                Paths = new[] { "/wp-login.php" },
                Reason = "scanner noise",
                CreatedBy = "tests"
            });

            Assert.Equal(1, result.CandidateCount);
            Assert.Equal(1, result.WrittenCount);

            var json = File.ReadAllText(ignoredPath);
            Assert.Contains("\"path\": \"/wp-login.php\"", json, StringComparison.Ordinal);
            Assert.Contains("\"reason\": \"scanner noise\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("/docs/instal", json, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ApplyReviewCandidates_MergesReviewedCandidatesWithoutPowerShell()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-apply-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var redirectCandidatesPath = Path.Combine(root, "Build", "link-reports", "404-promoted-candidates.json");
            var ignoredCandidatesPath = Path.Combine(root, "Build", "link-reports", "ignored-404-candidates.json");
            var redirectsPath = Path.Combine(root, "data", "links", "redirects.json");
            var ignoredPath = Path.Combine(root, "data", "links", "ignored-404.json");
            Directory.CreateDirectory(Path.GetDirectoryName(redirectCandidatesPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(redirectsPath)!);

            File.WriteAllText(redirectCandidatesPath,
                """
                {
                  "redirects": [
                    {
                      "id": "reviewed",
                      "sourcePath": "/docs/instal",
                      "targetUrl": "/docs/install/",
                      "enabled": false,
                      "source": "404-promoted"
                    }
                  ]
                }
                """);
            File.WriteAllText(ignoredCandidatesPath,
                """
                {
                  "ignored404": [
                    {
                      "path": "/wp-login.php",
                      "reason": "scanner noise"
                    }
                  ]
                }
                """);
            File.WriteAllText(redirectsPath, "{ \"redirects\": [] }");
            File.WriteAllText(ignoredPath, "{ \"ignored404\": [] }");

            var result = WebLinkService.ApplyReviewCandidates(new WebLinkReviewApplyOptions
            {
                ApplyRedirects = true,
                ApplyIgnored404 = true,
                RedirectCandidatesPath = redirectCandidatesPath,
                RedirectsPath = redirectsPath,
                Ignored404CandidatesPath = ignoredCandidatesPath,
                Ignored404Path = ignoredPath
            });

            Assert.False(result.DryRun);
            Assert.NotNull(result.Redirects);
            Assert.NotNull(result.Ignored404);
            Assert.Equal(1, result.Redirects.CandidateCount);
            Assert.Equal(1, result.Redirects.WrittenCount);
            Assert.Equal(1, result.Ignored404.CandidateCount);
            Assert.Equal(1, result.Ignored404.WrittenCount);

            var redirectJson = File.ReadAllText(redirectsPath);
            var ignoredJson = File.ReadAllText(ignoredPath);
            Assert.Contains("\"sourcePath\": \"/docs/instal\"", redirectJson, StringComparison.Ordinal);
            Assert.Contains("\"enabled\": false", redirectJson, StringComparison.Ordinal);
            Assert.Contains("\"path\": \"/wp-login.php\"", ignoredJson, StringComparison.Ordinal);

            var duplicateResult = WebLinkService.ApplyReviewCandidates(new WebLinkReviewApplyOptions
            {
                ApplyRedirects = true,
                ApplyIgnored404 = true,
                RedirectCandidatesPath = redirectCandidatesPath,
                RedirectsPath = redirectsPath,
                Ignored404CandidatesPath = ignoredCandidatesPath,
                Ignored404Path = ignoredPath
            });

            Assert.Equal(1, duplicateResult.Redirects!.SkippedDuplicateCount);
            Assert.Equal(1, duplicateResult.Ignored404!.SkippedDuplicateCount);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ApplyReviewCandidates_FailsWhenRequestedCandidateFileIsMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-apply-review-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var redirectsPath = Path.Combine(root, "data", "links", "redirects.json");
            Directory.CreateDirectory(Path.GetDirectoryName(redirectsPath)!);
            File.WriteAllText(redirectsPath, "{ \"redirects\": [] }");
            var missingCandidatesPath = Path.Combine(root, "Build", "link-reports", "missing-candidates.json");

            var exception = Assert.Throws<FileNotFoundException>(() => WebLinkService.ApplyReviewCandidates(new WebLinkReviewApplyOptions
            {
                ApplyRedirects = true,
                RedirectCandidatesPath = missingCandidatesPath,
                RedirectsPath = redirectsPath
            }));

            Assert.Equal(missingCandidatesPath, exception.FileName);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Validate_LanguageRootHostTreatsPrefixedAndRootTargetsAsSame()
    {
        var dataSet = new WebLinkDataSet
        {
            LanguageRootHosts = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["evotec.pl"] = "pl"
            },
            Redirects = new[]
            {
                new LinkRedirectRule
                {
                    Id = "localized",
                    SourceHost = "evotec.pl",
                    SourcePath = "/stary/",
                    TargetUrl = "/pl/blog/current/",
                    Status = 301
                },
                new LinkRedirectRule
                {
                    Id = "rooted",
                    SourceHost = "evotec.pl",
                    SourcePath = "/stary",
                    TargetUrl = "https://evotec.pl/blog/current/",
                    Status = 301,
                    AllowExternal = true
                }
            }
        };

        var result = WebLinkService.Validate(dataSet);

        Assert.True(result.Success);
        Assert.Contains(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE_SAME_TARGET");
        Assert.DoesNotContain(result.Issues, issue => issue.Code == "PFLINK.REDIRECT.DUPLICATE");
    }

    [Fact]
    public void ExportApache_StripsLanguagePrefixForLanguageRootHosts()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-export-language-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var outPath = Path.Combine(root, "links.conf");
            var dataSet = new WebLinkDataSet
            {
                Redirects = new[]
                {
                    new LinkRedirectRule
                    {
                        Id = "legacy-pl",
                        SourceHost = "evotec.pl",
                        SourcePath = "/stary/",
                        TargetUrl = "/pl/blog/current/",
                        Status = 301
                    }
                }
            };

            WebLinkService.ExportApache(dataSet, new WebLinkApacheExportOptions
            {
                OutputPath = outPath,
                LanguageRootHosts = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["evotec.pl"] = "pl"
                }
            });

            var apache = File.ReadAllText(outPath);
            Assert.Contains("RewriteRule ^/?stary/?$ /blog/current/ [R=301,L,QSD]", apache, StringComparison.Ordinal);
            Assert.DoesNotContain("/pl/blog/current/", apache, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Load_ReadsJsonAndCompatibilityCsv()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-load-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var redirectsPath = Path.Combine(root, "redirects.json");
            var csvPath = Path.Combine(root, "legacy.csv");
            File.WriteAllText(redirectsPath,
                """
                {
                  "redirects": [
                    {
                      "id": "manual",
                      "sourcePath": "/manual/",
                      "targetUrl": "/target/",
                      "status": 301
                    }
                  ]
                }
                """);
            File.WriteAllText(csvPath,
                """
                legacy_url,target_url,status,language
                /?page_id=40,/contact/,301,pl
                """);

            var dataSet = WebLinkService.Load(new WebLinkLoadOptions
            {
                RedirectsPath = redirectsPath,
                RedirectCsvPaths = new[] { csvPath },
                Hosts = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["pl"] = "evotec.pl"
                }
            });

            Assert.Equal(2, dataSet.Redirects.Length);
            Assert.Equal("evotec.pl", dataSet.Redirects.Single(rule => rule.SourceQuery == "page_id=40").SourceHost);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Load_MergesOrderedShortlinkSourcesAndTracksEachPathOnce()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-shortlink-sources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var primaryPath = Path.Combine(root, "shortlinks.json");
            var overlayPath = Path.Combine(root, "managed-shortlinks.json");
            var missingPath = Path.Combine(root, "missing-shortlinks.json");
            File.WriteAllText(primaryPath,
                """
                [
                  {
                    "slug": "docs",
                    "host": "evo.yt",
                    "targetUrl": "https://evotec.xyz/docs/",
                    "owner": "evotec",
                    "allowExternal": true
                  }
                ]
                """);
            File.WriteAllText(overlayPath,
                """
                {
                  "shortlinks": [
                    {
                      "slug": "release",
                      "host": "evo.yt",
                      "targetUrl": "https://evotec.xyz/releases/",
                      "owner": "release-service",
                      "allowExternal": true
                    }
                  ]
                }
                """);

            var dataSet = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinksPath = primaryPath,
                ShortlinkPaths = new[] { overlayPath, primaryPath, missingPath }
            });

            Assert.Equal(new[] { "docs", "release" }, dataSet.Shortlinks.Select(static link => link.Slug));
            Assert.Equal(new[] { Path.GetFullPath(primaryPath), Path.GetFullPath(overlayPath) }, dataSet.UsedSources);
            Assert.Equal(Path.GetFullPath(missingPath), Assert.Single(dataSet.MissingSources));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Load_PreservesCaseDistinctOverlayFilesOnCaseSensitivePlatforms()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-case-sensitive-overlays-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var upperPath = Path.Combine(root, "Managed.json");
            var lowerPath = Path.Combine(root, "managed.json");
            File.WriteAllText(upperPath,
                """
                [{ "slug": "upper", "host": "evo.yt", "targetUrl": "https://example.test/upper", "owner": "test", "allowExternal": true }]
                """);
            File.WriteAllText(lowerPath,
                """
                [{ "slug": "lower", "host": "evo.yt", "targetUrl": "https://example.test/lower", "owner": "test", "allowExternal": true }]
                """);
            if (string.Equals(File.ReadAllText(upperPath), File.ReadAllText(lowerPath), StringComparison.Ordinal))
                return;

            var dataSet = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinkPaths = new[] { upperPath, lowerPath }
            });

            Assert.Equal(new[] { "upper", "lower" }, dataSet.Shortlinks.Select(static link => link.Slug));
            Assert.Equal(new[] { Path.GetFullPath(upperPath), Path.GetFullPath(lowerPath) }, dataSet.UsedSources);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Load_DeduplicatesCaseAliasesOnCaseInsensitiveVolumes()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-case-insensitive-aliases-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var upperPath = Path.Combine(root, "Managed.json");
            var lowerPath = Path.Combine(root, "managed.json");
            File.WriteAllText(upperPath,
                """
                [{ "slug": "single", "host": "evo.yt", "targetUrl": "https://example.test/single", "owner": "test", "allowExternal": true }]
                """);
            if (!File.Exists(lowerPath))
                return;

            var dataSet = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinksPath = upperPath,
                ShortlinkPaths = new[] { lowerPath }
            });

            Assert.Equal("single", Assert.Single(dataSet.Shortlinks).Slug);
            Assert.Equal(Path.GetFullPath(upperPath), Assert.Single(dataSet.UsedSources));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Load_ValidatesConflictsAcrossPrimaryAndAdditionalShortlinks()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-shortlink-conflict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var primaryPath = Path.Combine(root, "shortlinks.json");
            var overlayPath = Path.Combine(root, "managed-shortlinks.json");
            File.WriteAllText(primaryPath,
                """
                [{ "slug": "docs", "host": "evo.yt", "targetUrl": "https://evotec.xyz/docs/", "owner": "evotec", "allowExternal": true }]
                """);
            File.WriteAllText(overlayPath,
                """
                [{ "slug": "docs", "host": "evo.yt", "targetUrl": "https://evotec.xyz/other/", "owner": "managed", "allowExternal": true }]
                """);

            var dataSet = WebLinkService.Load(new WebLinkLoadOptions
            {
                ShortlinksPath = primaryPath,
                ShortlinkPaths = new[] { overlayPath }
            });
            var result = WebLinkService.Validate(dataSet);

            Assert.Equal(Path.GetFullPath(primaryPath), dataSet.Shortlinks[0].OriginPath);
            Assert.Equal(Path.GetFullPath(overlayPath), dataSet.Shortlinks[1].OriginPath);
            Assert.False(result.Success);
            Assert.Single(result.Issues, static issue => issue.Code == "PFLINK.SHORTLINK.DUPLICATE");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Load_ReadsWrappedRedirectsCaseInsensitively()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-load-wrapper-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var redirectsPath = Path.Combine(root, "redirects.json");
            File.WriteAllText(redirectsPath,
                """
                {
                  "Redirects": [
                    {
                      "id": "manual",
                      "sourcePath": "/manual/",
                      "targetUrl": "/target/",
                      "status": 301
                    }
                  ]
                }
                """);

            var dataSet = WebLinkService.Load(new WebLinkLoadOptions
            {
                RedirectsPath = redirectsPath
            });

            var redirect = Assert.Single(dataSet.Redirects);
            Assert.Equal("manual", redirect.Id);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void GenerateLegacyAmpRedirects_EmitsHostScopedAmpContinuityCsv()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-legacy-amp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "legacy.csv");
            var outputPath = Path.Combine(root, "legacy-amp.csv");
            File.WriteAllText(sourcePath,
                """
                legacy_url,target_url,status,language
                /old-post/#section,/new-post/,301,en
                /oferta/uslugi-serwisowe/,/pl/uslugi-serwisowe/,301,pl
                https://evotec.xyz/already/amp/,/already/,301,en
                /?p=123,/query-target/,301,en
                /bad-status/,/should-not-emit/,200,en
                /#section,/new-home/,301,en
                /retired/,/,301,en
                """);

            var result = WebLinkService.GenerateLegacyAmpRedirects(new WebLegacyAmpRedirectOptions
            {
                SourceCsvPath = sourcePath,
                OutputCsvPath = outputPath,
                DefaultEnglishHost = "evotec.xyz",
                DefaultPolishHost = "evotec.pl"
            });

            Assert.Equal(7, result.SourceRowCount);
            Assert.Equal(3, result.GeneratedCount);
            Assert.Equal(4, result.SkippedCount);
            var csv = File.ReadAllText(outputPath);
            Assert.Contains("\"https://evotec.xyz/retired/amp/\",\"https://evotec.xyz/\",\"301\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"https://evotec.xyz/old-post/amp/\",\"https://evotec.xyz/new-post/\",\"301\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"https://evotec.pl/oferta/uslugi-serwisowe/amp/\",\"https://evotec.pl/uslugi-serwisowe/\",\"301\"", csv, StringComparison.Ordinal);
            Assert.DoesNotContain("already/amp/amp", csv, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("?p=123", csv, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("should-not-emit", csv, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void GenerateLegacyAmpRedirects_RequiresDefaultHostsForRelativeRows()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-legacy-amp-hosts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "legacy.csv");
            var outputPath = Path.Combine(root, "legacy-amp.csv");
            File.WriteAllText(sourcePath,
                """
                legacy_url,target_url,status,language
                /old-post/,/new-post/,301,en
                """);

            var ex = Assert.Throws<ArgumentException>(() => WebLinkService.GenerateLegacyAmpRedirects(new WebLegacyAmpRedirectOptions
            {
                SourceCsvPath = sourcePath,
                OutputCsvPath = outputPath
            }));

            Assert.Contains("default language", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData("source_url,target_url,status,language", "legacy_url")]
    [InlineData("legacy_url,destination,status,language", "target_url")]
    public void GenerateLegacyAmpRedirects_ThrowsForMissingRequiredCsvHeaders(string header, string expectedColumn)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-legacy-amp-headers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "legacy.csv");
            var outputPath = Path.Combine(root, "legacy-amp.csv");
            File.WriteAllText(sourcePath, header + Environment.NewLine + "/old-post/,/new-post/,301,en");

            var ex = Assert.Throws<InvalidOperationException>(() => WebLinkService.GenerateLegacyAmpRedirects(new WebLegacyAmpRedirectOptions
            {
                SourceCsvPath = sourcePath,
                OutputCsvPath = outputPath,
                DefaultEnglishHost = "example.test",
                DefaultPolishHost = "pl.example.test"
            }));

            Assert.Contains(expectedColumn, ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void GenerateLegacyAmpRedirects_RejectsDefaultHostWithPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-legacy-amp-host-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "legacy.csv");
            var outputPath = Path.Combine(root, "legacy-amp.csv");
            File.WriteAllText(sourcePath,
                """
                legacy_url,target_url,status,language
                /old-post/,/new-post/,301,en
                """);

            var ex = Assert.Throws<ArgumentException>(() => WebLinkService.GenerateLegacyAmpRedirects(new WebLegacyAmpRedirectOptions
            {
                SourceCsvPath = sourcePath,
                OutputCsvPath = outputPath,
                DefaultEnglishHost = "https://example.test/path",
                DefaultPolishHost = "pl.example.test"
            }));

            Assert.Contains("without a path", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void GenerateLegacyAmpRedirects_UsesLanguageHostMapForReusableSites()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-legacy-amp-language-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "legacy.csv");
            var outputPath = Path.Combine(root, "legacy-amp.csv");
            File.WriteAllText(sourcePath,
                """
                legacy_url,target_url,status,language
                /article-fr/,/fr/article-current/,301,fr
                """);

            var result = WebLinkService.GenerateLegacyAmpRedirects(new WebLegacyAmpRedirectOptions
            {
                SourceCsvPath = sourcePath,
                OutputCsvPath = outputPath,
                LanguageHosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["en"] = "example.test",
                    ["fr"] = "fr.example.test"
                }
            });

            Assert.Equal(1, result.GeneratedCount);
            var csv = File.ReadAllText(outputPath);
            Assert.Contains("\"https://fr.example.test/article-fr/amp/\",\"https://fr.example.test/article-current/\",\"301\"", csv, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void GenerateLegacyAmpRedirects_PreservesHostFromAbsoluteLegacyRows()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-links-legacy-amp-absolute-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "legacy.csv");
            var outputPath = Path.Combine(root, "legacy-amp.csv");
            File.WriteAllText(sourcePath,
                """
                legacy_url,target_url,status,language
                https://archive.example.test/old-post/,/new-post/,301,en
                """);

            var result = WebLinkService.GenerateLegacyAmpRedirects(new WebLegacyAmpRedirectOptions
            {
                SourceCsvPath = sourcePath,
                OutputCsvPath = outputPath,
                DefaultEnglishHost = "example.test",
                DefaultPolishHost = "pl.example.test"
            });

            Assert.Equal(1, result.GeneratedCount);
            var csv = File.ReadAllText(outputPath);
            Assert.Contains("\"https://archive.example.test/old-post/amp/\",\"https://archive.example.test/new-post/\",\"301\"", csv, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
