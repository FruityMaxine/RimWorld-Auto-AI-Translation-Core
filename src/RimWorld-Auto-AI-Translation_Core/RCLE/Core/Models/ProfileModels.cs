using System;
using System.Collections.Generic;

namespace Rcle.Core.Models
{
    public sealed class ModDependency
    {
        public string PackageId { get; set; }
        public string DisplayName { get; set; }
        public string SteamWorkshopUrl { get; set; }
    }

    /// <summary>Metadata collected from the local mod folder (nothing here is invented).</summary>
    public sealed class LocalModMetadata
    {
        public string RootDir { get; set; }
        public string PackageId { get; set; }
        public string Name { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string ModVersion { get; set; }
        public string PublishedFileId { get; set; }
        public List<string> SupportedVersions { get; set; }
        public List<ModDependency> Dependencies { get; set; }
        /// <summary>LoadFolders.xml: version tag ("v1.7" or "default") -> relative folders. "/" means root.</summary>
        public Dictionary<string, List<string>> LoadFolders { get; set; }
        public string ReadmeText { get; set; }
        public string ChangelogText { get; set; }
        public Dictionary<string, string> ExtraDocuments { get; set; }
        public List<string> DllFiles { get; set; }
        public List<string> DllIdentities { get; set; }
        public List<string> Languages { get; set; }
        public List<string> DefFilePaths { get; set; }
        public Dictionary<string, int> DefTypeCounts { get; set; }
        public Dictionary<string, int> DefNameSamples { get; set; }
        public int KeyedFileCount { get; set; }
        public string SourceFingerprint { get; set; }
        public List<string> Warnings { get; set; }

        public LocalModMetadata()
        {
            SupportedVersions = new List<string>();
            Dependencies = new List<ModDependency>();
            LoadFolders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            ExtraDocuments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            DllFiles = new List<string>();
            DllIdentities = new List<string>();
            Languages = new List<string>();
            DefFilePaths = new List<string>();
            DefTypeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            DefNameSamples = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Warnings = new List<string>();
        }
    }

    public sealed class WorkshopMetadata
    {
        public string WorkshopId { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public List<string> Tags { get; set; }
        public string CreatorSteamId { get; set; }
        public string AuthorName { get; set; }
        public long TimeUpdatedUnix { get; set; }
        public string TimeUpdatedUtc { get; set; }
        public string Url { get; set; }
        public string FetchedAtUtc { get; set; }
        public string Source { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// Per-mod context profile. Every mod owns one, persisted as profile.json under its data folder.
    /// Fields not evidenced by local files, Workshop metadata or AI enrichment stay empty on purpose.
    /// </summary>
    public sealed class ModProfile
    {
        public int SchemaVersion { get; set; } = 1;
        public string PackageId { get; set; }
        public string ModName { get; set; }
        public string Author { get; set; }
        public string WorkshopId { get; set; }
        public string ModVersion { get; set; }
        public List<string> Genre { get; set; } = new List<string>();
        public string HistoricalEra { get; set; } = "";
        public string TechnologyLevel { get; set; } = "";
        public string WorldSetting { get; set; } = "";
        public string SocialStructure { get; set; } = "";
        public string MilitarySystem { get; set; } = "";
        public string ReligiousSystem { get; set; } = "";
        public List<string> MajorConcepts { get; set; } = new List<string>();
        public List<string> Factions { get; set; } = new List<string>();
        public List<string> Races { get; set; } = new List<string>();
        public List<string> Organizations { get; set; } = new List<string>();
        public List<string> ImportantCharacters { get; set; } = new List<string>();
        public string TranslationStyle { get; set; } = "";
        public List<string> SpecialTerminology { get; set; } = new List<string>();
        public List<string> SourceMetadata { get; set; } = new List<string>();
        public double Confidence { get; set; }
        public string Description { get; set; } = "";
        public string WorkshopDescription { get; set; } = "";
        public string ReadmeExcerpt { get; set; } = "";
        public List<ModDependency> Dependencies { get; set; } = new List<ModDependency>();
        public string LocalFingerprint { get; set; } = "";
        public string WorkshopFingerprint { get; set; } = "";
        /// <summary>Version of this profile document; incremented each time stored content changes.</summary>
        public int ProfileVersion { get; set; }
        public string CreatedAtUtc { get; set; } = "";
        public string UpdatedAtUtc { get; set; } = "";
        public string GeneratedBy { get; set; } = "rules.v1";
        /// <summary>Fields edited by a human; automatic rebuilds must not overwrite them.</summary>
        public List<string> HumanEditedFields { get; set; } = new List<string>();
        public string ContentHash { get; set; } = "";
    }

    /// <summary>An optional AI proposal for profile fields. Only fills empty fields unless explicitly allowed.</summary>
    public sealed class ProfileSuggestion
    {
        public List<string> Genre { get; set; }
        public string HistoricalEra { get; set; }
        public string TechnologyLevel { get; set; }
        public string WorldSetting { get; set; }
        public string SocialStructure { get; set; }
        public string MilitarySystem { get; set; }
        public string ReligiousSystem { get; set; }
        public List<string> MajorConcepts { get; set; }
        public List<string> SpecialTerminology { get; set; }
        public string TranslationStyle { get; set; }
        public double Confidence { get; set; }
    }
}
