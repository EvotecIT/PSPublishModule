using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectCatalogTask
{
    internal sealed class ProductChannelData
    {
        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("label")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Label { get; set; }

        [JsonPropertyName("status")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Status { get; set; }

        [JsonPropertyName("url")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Url { get; set; }

        [JsonPropertyName("command")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Command { get; set; }

        [JsonPropertyName("note")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Note { get; set; }

        [JsonPropertyName("platforms")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[]? Platforms { get; set; }
    }

    internal sealed class ProjectBrandData
    {
        [JsonPropertyName("accent")]
        public string? Accent { get; set; }

        [JsonPropertyName("icon")]
        public string? Icon { get; set; }

        [JsonPropertyName("iconWidth")]
        public int IconWidth { get; set; }

        [JsonPropertyName("iconHeight")]
        public int IconHeight { get; set; }

        [JsonPropertyName("socialImage")]
        public string? SocialImage { get; set; }

        [JsonPropertyName("socialImageWidth")]
        public int SocialImageWidth { get; set; }

        [JsonPropertyName("socialImageHeight")]
        public int SocialImageHeight { get; set; }
    }

    internal sealed class ProductPresentationData
    {
        [JsonPropertyName("layout")]
        public string? Layout { get; set; }

        [JsonPropertyName("category")]
        public string? Category { get; set; }

        [JsonPropertyName("tagline")]
        public string? Tagline { get; set; }

        [JsonPropertyName("applicationCategory")]
        public string? ApplicationCategory { get; set; }

        [JsonPropertyName("platforms")]
        public string[]? Platforms { get; set; }

        [JsonPropertyName("availability")]
        public string? Availability { get; set; }

        [JsonPropertyName("availabilityLabel")]
        public string? AvailabilityLabel { get; set; }

        [JsonPropertyName("primaryAction")]
        public ProductActionData? PrimaryAction { get; set; }

        [JsonPropertyName("secondaryAction")]
        public ProductActionData? SecondaryAction { get; set; }

        [JsonPropertyName("highlights")]
        public List<ProductHighlightData>? Highlights { get; set; }

        [JsonPropertyName("media")]
        public List<ProductMediaData>? Media { get; set; }

        /// <summary>Product page route; set by the catalog when the site generates separate product pages.</summary>
        [JsonPropertyName("path")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Path { get; set; }

        /// <summary>Overrides whether the product also keeps a /projects/ page (defaults to having public source, docs, API, or examples).</summary>
        [JsonPropertyName("projectPage")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? ProjectPage { get; set; }

        /// <summary>The product's project page route, or null when it only has a product page. Computed by the catalog; not an input.</summary>
        [JsonPropertyName("projectPath")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ProjectPath { get; set; }

        [JsonPropertyName("channels")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ProductChannelData>? Channels { get; set; }
    }

    internal sealed class ProductActionData
    {
        [JsonPropertyName("label")]
        public string? Label { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }
    }

    internal sealed class ProductHighlightData
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("text")]
        public string? Text { get; set; }
    }

    internal sealed class ProductMediaData
    {
        [JsonPropertyName("light")]
        public string? Light { get; set; }

        [JsonPropertyName("dark")]
        public string? Dark { get; set; }

        [JsonPropertyName("src")]
        public string? Src { get; set; }

        [JsonPropertyName("alt")]
        public string? Alt { get; set; }

        [JsonPropertyName("caption")]
        public string? Caption { get; set; }

        [JsonPropertyName("width")]
        public int Width { get; set; }

        [JsonPropertyName("height")]
        public int Height { get; set; }

        [JsonPropertyName("role")]
        public string? Role { get; set; }

        [JsonPropertyName("frame")]
        public string? Frame { get; set; }

        [JsonPropertyName("fit")]
        public string? Fit { get; set; }

        [JsonPropertyName("position")]
        public string? Position { get; set; }
    }
}
