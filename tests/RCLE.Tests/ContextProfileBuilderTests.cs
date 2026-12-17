// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rcle.Core.Context;
using Rcle.Core.Models;
using Xunit;

namespace Rcle.Tests
{
    public class ContextProfileBuilderTests
    {
        private static LocalModMetadata MedievalLocal()
        {
            return new LocalModMetadata
            {
                PackageId = "test.builder.medieval",
                Name = "Medieval Lords",
                Author = "Tester",
                Description = "A medieval mod adding knights, lords, manors and fiefs. Rule your feudal realm.",
                ModVersion = "1.0",
                ReadmeText = "Raise knights, manage your manor and swear fealty to your liege. A medieval overhaul.",
                DefNameSamples = new Dictionary<string, int> { { "KnightManor", 1 }, { "FeudalLevy", 1 } },
                DefTypeCounts = new Dictionary<string, int> { { "ThingDef", 2 } },
                SourceFingerprint = new string('a', 64)
            };
        }

        private static WorkshopMetadata MedievalWorkshop()
        {
            return new WorkshopMetadata
            {
                WorkshopId = "123456",
                Title = "Medieval Lords",
                Description = "Knights, manors and fiefs in a medieval world.",
                Tags = new List<string> { "Medieval" },
                CreatorSteamId = "76561198000000000",
                TimeUpdatedUnix = 1700000000
            };
        }

        private static LocalModMetadata SciFiLocal()
        {
            return new LocalModMetadata
            {
                PackageId = "test.builder.scifi",
                Name = "Starfall Cybernetics",
                Author = "Tester",
                Description = "Adds neural interfaces, quantum computing, cybernetic augments and starship components.",
                DefNameSamples = new Dictionary<string, int> { { "NeuralStack", 1 }, { "QuantumCore", 1 }, { "StarshipHull", 1 } },
                DefTypeCounts = new Dictionary<string, int> { { "ThingDef", 3 } },
                SourceFingerprint = new string('b', 64)
            };
        }

        private static WorkshopMetadata SciFiWorkshop()
        {
            return new WorkshopMetadata
            {
                WorkshopId = "222222",
                Title = "Starfall Cybernetics",
                Description = "Cyberpunk colony expansion with neural implants and quantum tech.",
                Tags = new List<string> { "Sci-Fi", "Cyberpunk" },
                CreatorSteamId = "76561198000000001",
                TimeUpdatedUnix = 1700000100
            };
        }

        private static LocalModMetadata NeutralLocal()
        {
            return new LocalModMetadata
            {
                PackageId = "test.builder.neutral",
                Name = "Hat Workshop",
                Author = "Tester",
                Description = "Adds a new workbench and a recipe for crafting hats. No story content, no combat changes.",
                DefNameSamples = new Dictionary<string, int> { { "HatBench", 1 }, { "HatRecipe", 1 } },
                DefTypeCounts = new Dictionary<string, int> { { "ThingDef", 1 }, { "RecipeDef", 1 } }
            };
        }

        private static WorkshopMetadata NeutralWorkshop()
        {
            return new WorkshopMetadata
            {
                WorkshopId = "333333",
                Title = "Hat Workshop",
                Description = "Adds hats and a workbench for your colony.",
                Tags = new List<string> { "Decor" }
            };
        }

        [Fact]
        public void Build_MedievalSample_InfersMedievalLowTechAndConcepts()
        {
            ModProfile p = ModProfileBuilder.Build(MedievalLocal(), MedievalWorkshop());

            Assert.Contains("medieval", p.Genre);
            Assert.DoesNotContain("sci-fi", p.Genre);
            Assert.DoesNotContain("modern", p.Genre);
            Assert.Contains("低技术", p.TechnologyLevel);
            Assert.Contains("封建", p.TechnologyLevel);
            Assert.Equal("中世纪", p.HistoricalEra);
            Assert.Contains("中世纪", p.WorldSetting);
            Assert.Contains("封建", p.SocialStructure);
            Assert.Contains("骑士", p.MilitarySystem);
            Assert.Equal("", p.ReligiousSystem);
            Assert.Contains("Knight", p.MajorConcepts);
            Assert.Contains("Feudalism", p.MajorConcepts);
            Assert.Contains("Lord", p.MajorConcepts);
            Assert.Contains("Manor", p.MajorConcepts);
            Assert.DoesNotContain("Neural", p.MajorConcepts);
            Assert.Equal(ModProfileBuilder.NeutralTranslationStyle, p.TranslationStyle);

            Assert.Contains("About.xml", p.SourceMetadata);
            Assert.Contains("README.md", p.SourceMetadata);
            Assert.Contains("steam_workshop", p.SourceMetadata);
            Assert.Contains("Defs", p.SourceMetadata);
            Assert.Contains("rules.genre_lexicon", p.SourceMetadata);
            Assert.Contains("rules.technology_lexicon", p.SourceMetadata);
            Assert.Contains("rules.concept_lexicon", p.SourceMetadata);
            Assert.DoesNotContain("ai_suggestion", p.SourceMetadata);
            Assert.Equal("rules.v1", p.GeneratedBy);

            Assert.Equal("test.builder.medieval", p.PackageId);
            Assert.Equal("Medieval Lords", p.ModName);
            Assert.Equal("Tester", p.Author);
            Assert.Equal("123456", p.WorkshopId);
            Assert.Equal("1.0", p.ModVersion);
            Assert.Equal(1, p.SchemaVersion);
            Assert.Equal(MedievalLocal().Description, p.Description);
            Assert.Equal(MedievalLocal().ReadmeText, p.ReadmeExcerpt);
            Assert.Equal(new string('a', 64), p.LocalFingerprint);
            Assert.Equal(64, p.WorkshopFingerprint.Length);
            Assert.Equal(0.85, p.Confidence, 3);
            Assert.Equal(0, p.ProfileVersion);
            Assert.Equal("", p.ContentHash);
            Assert.Empty(p.HumanEditedFields);
            Assert.Empty(p.SpecialTerminology);
            Assert.Empty(p.Factions);
        }

        [Fact]
        public void Build_SciFiSample_InfersSciFiHighTechAndConcepts()
        {
            ModProfile p = ModProfileBuilder.Build(SciFiLocal(), SciFiWorkshop());

            Assert.Contains("sci-fi", p.Genre);
            Assert.DoesNotContain("medieval", p.Genre);
            Assert.DoesNotContain("fantasy", p.Genre);
            Assert.Contains("高科技", p.TechnologyLevel);
            Assert.DoesNotContain("低技术", p.TechnologyLevel);
            Assert.Contains("未来", p.HistoricalEra);
            Assert.Contains("科幻", p.WorldSetting);
            Assert.Contains("Neural Interface", p.MajorConcepts);
            Assert.Contains("Neural", p.MajorConcepts);
            Assert.Contains("Quantum", p.MajorConcepts);
            Assert.Contains("Cybernetics", p.MajorConcepts);
            Assert.Contains("Starship", p.MajorConcepts);
            Assert.DoesNotContain("Knight", p.MajorConcepts);
            Assert.Contains("rules.genre_lexicon", p.SourceMetadata);
            Assert.Contains("rules.technology_lexicon", p.SourceMetadata);
            Assert.Contains("rules.concept_lexicon", p.SourceMetadata);
            Assert.DoesNotContain("README.md", p.SourceMetadata);
            Assert.Equal("rules.v1", p.GeneratedBy);
            Assert.Equal(0.70, p.Confidence, 3);
        }

        [Fact]
        public void Build_NeutralSample_HasNoThemeEvidence_AndLowishConfidence()
        {
            ModProfile p = ModProfileBuilder.Build(NeutralLocal(), NeutralWorkshop());

            Assert.Empty(p.Genre);
            Assert.Equal("", p.TechnologyLevel);
            Assert.Equal("", p.HistoricalEra);
            Assert.Equal("", p.WorldSetting);
            Assert.Equal("", p.SocialStructure);
            Assert.Equal("", p.MilitarySystem);
            Assert.Equal("", p.ReligiousSystem);
            Assert.Empty(p.MajorConcepts);
            Assert.Empty(p.SpecialTerminology);
            Assert.Equal(new[] { "About.xml", "steam_workshop", "Defs" }, p.SourceMetadata);
            Assert.DoesNotContain("rules.genre_lexicon", p.SourceMetadata);
            Assert.Equal(0.55, p.Confidence, 3);
            Assert.Equal(ModProfileBuilder.NeutralTranslationStyle, p.TranslationStyle);
        }

        [Fact]
        public void Build_NoEvidence_LeavesEverythingEmpty_WithZeroConfidence()
        {
            ModProfile p = ModProfileBuilder.Build(new LocalModMetadata());

            Assert.Empty(p.Genre);
            Assert.Equal("", p.TechnologyLevel);
            Assert.Equal("", p.HistoricalEra);
            Assert.Equal("", p.WorldSetting);
            Assert.Equal("", p.SocialStructure);
            Assert.Equal("", p.MilitarySystem);
            Assert.Equal("", p.ReligiousSystem);
            Assert.Empty(p.MajorConcepts);
            Assert.Empty(p.SourceMetadata);
            Assert.Equal(0.0, p.Confidence);
            Assert.Equal("rules.v1", p.GeneratedBy);
            Assert.Equal(ModProfileBuilder.NeutralTranslationStyle, p.TranslationStyle);
            Assert.Empty(p.Dependencies);
        }

        [Fact]
        public void Build_NullLocal_DoesNotThrow()
        {
            ModProfile p = ModProfileBuilder.Build(null, null, null);
            Assert.NotNull(p);
            Assert.Empty(p.Genre);
            Assert.Equal(0.0, p.Confidence);
        }

        [Fact]
        public void KeywordMatcher_RespectsWordBoundaries_AndIsCaseInsensitive()
        {
            Assert.False(ProfileKeywordMatcher.Contains("A landlord management system.", "lord"));
            Assert.False(ProfileKeywordMatcher.Contains("His lordship rules the land.", "lord"));
            Assert.False(ProfileKeywordMatcher.Contains("warlord", "lord"));
            Assert.True(ProfileKeywordMatcher.Contains("The lord rules the land.", "lord"));
            Assert.True(ProfileKeywordMatcher.Contains("The Lord's manor", "lord"));
            Assert.True(ProfileKeywordMatcher.Contains("The LORDS gathered", "lords"));
            Assert.False(ProfileKeywordMatcher.Contains("The LORDS gathered", "lord"));

            Assert.True(ProfileKeywordMatcher.Contains("A sci-fi mod", "sci-fi"));
            Assert.True(ProfileKeywordMatcher.Contains("A SCI FI mod", "sci-fi"));
            Assert.True(ProfileKeywordMatcher.Contains("A science fiction mod", "science fiction"));
            Assert.True(ProfileKeywordMatcher.Contains("中世纪骑士与领主", "骑士"));
            Assert.True(ProfileKeywordMatcher.Contains("中世纪骑士与领主", "中世纪"));
            Assert.False(ProfileKeywordMatcher.Contains("modernity", "modern"));
            Assert.False(ProfileKeywordMatcher.Contains("quantum entangled", "quantum computing"));

            Assert.Equal("Neural Stack", ProfileKeywordMatcher.SplitIdentifierForMatching("NeuralStack"));
            Assert.Equal("FTL Drive", ProfileKeywordMatcher.SplitIdentifierForMatching("FTLDrive"));
            Assert.Equal("neural stack", ProfileKeywordMatcher.SplitIdentifierForMatching("neural_stack"));
            Assert.Equal("Knight Manor", ProfileKeywordMatcher.SplitIdentifierForMatching("KnightManor"));
        }

        [Fact]
        public void Build_LandlordText_IsNotMistakenForMedieval()
        {
            var local = new LocalModMetadata
            {
                PackageId = "test.builder.landlord",
                Name = "Rental Manager",
                Description = "Adds a landlord management system. Collect rent from tenants and manage your properties.",
                DefNameSamples = new Dictionary<string, int> { { "RentalContract", 1 } }
            };

            ModProfile p = ModProfileBuilder.Build(local, null);

            Assert.Empty(p.Genre);
            Assert.DoesNotContain("Lord", p.MajorConcepts);
            Assert.Equal("", p.SocialStructure);
            Assert.Equal("", p.TechnologyLevel);
            Assert.Equal(0.35, p.Confidence, 3); // About 0.20 + Defs 0.15；无任何规则命中
            Assert.DoesNotContain("rules.genre_lexicon", p.SourceMetadata);
        }

        [Fact]
        public void Build_DefNameSamples_AreSplitForMatching()
        {
            var local = new LocalModMetadata
            {
                PackageId = "test.builder.defs",
                Name = "Misc Pack",
                Description = "Adds a new workbench and several recipes.",
                DefNameSamples = new Dictionary<string, int> { { "QuantumCore", 1 }, { "NeuralInterface", 1 } }
            };

            ModProfile p = ModProfileBuilder.Build(local);

            Assert.Contains("sci-fi", p.Genre);
            Assert.Contains("高科技", p.TechnologyLevel);
            Assert.Contains("Quantum", p.MajorConcepts);
            Assert.Contains("Neural Interface", p.MajorConcepts);
            Assert.Contains("Defs", p.SourceMetadata);
            Assert.Contains("rules.genre_lexicon", p.SourceMetadata);
            Assert.DoesNotContain("README.md", p.SourceMetadata);
            Assert.DoesNotContain("steam_workshop", p.SourceMetadata);
            Assert.Equal(0.50, p.Confidence, 3); // About .20 + Defs .15 + rules .15
        }

        [Fact]
        public void Build_MissingSteam_LowersConfidence_ButDoesNotBlockRules()
        {
            ModProfile withSteam = ModProfileBuilder.Build(MedievalLocal(), MedievalWorkshop());
            ModProfile withoutSteam = ModProfileBuilder.Build(MedievalLocal(), null);

            Assert.Contains("medieval", withoutSteam.Genre);
            Assert.Contains("低技术", withoutSteam.TechnologyLevel);
            Assert.Equal(withSteam.HistoricalEra, withoutSteam.HistoricalEra);
            Assert.Equal(withSteam.WorldSetting, withoutSteam.WorldSetting);
            Assert.DoesNotContain("steam_workshop", withoutSteam.SourceMetadata);
            Assert.Equal(0.65, withoutSteam.Confidence, 3);
            Assert.Equal(0.85, withSteam.Confidence, 3);
            Assert.Equal(ModProfileBuilder.WeightSteam, withSteam.Confidence - withoutSteam.Confidence, 3);
            Assert.True(withoutSteam.Confidence > 0.5);
        }

        [Fact]
        public void Build_SuggestionOnNeutral_FillsOnlyEmptyFields_AndAppendsConcepts()
        {
            LocalModMetadata local = NeutralLocal();
            WorkshopMetadata workshop = NeutralWorkshop();
            ModProfile plain = ModProfileBuilder.Build(local, workshop);

            var suggestion = new ProfileSuggestion
            {
                Genre = new List<string> { "sci-fi", "Space Opera", "SCI-FI" },
                HistoricalEra = "远未来",
                TechnologyLevel = "测试高科技",
                WorldSetting = "测试的世界",
                SocialStructure = "测试社会结构",
                MilitarySystem = "测试军事体系",
                ReligiousSystem = "测试宗教体系",
                MajorConcepts = new List<string> { "Hat", "Knight", "hat", " " },
                SpecialTerminology = new List<string> { "Hatcraft", "Hatcraft" },
                TranslationStyle = "AI 覆盖风格（不应生效）",
                Confidence = 0.99
            };

            ModProfile p = ModProfileBuilder.Build(local, workshop, suggestion);

            Assert.Equal(new[] { "sci-fi", "space opera" }, p.Genre);
            Assert.Equal("远未来", p.HistoricalEra);
            Assert.Equal("测试高科技", p.TechnologyLevel);
            Assert.Equal("测试的世界", p.WorldSetting);
            Assert.Equal("测试社会结构", p.SocialStructure);
            Assert.Equal("测试军事体系", p.MilitarySystem);
            Assert.Equal("测试宗教体系", p.ReligiousSystem);
            Assert.Equal(new[] { "Hat", "Knight" }, p.MajorConcepts);
            Assert.Equal(new[] { "Hatcraft" }, p.SpecialTerminology);
            // TranslationStyle 规则总是给出中性值（非空），所以 suggestion 只补空 → 不覆盖。
            Assert.Equal(ModProfileBuilder.NeutralTranslationStyle, p.TranslationStyle);
            Assert.Equal(ModProfileBuilder.RulesWithSuggestionVersion, p.GeneratedBy);
            Assert.Contains("ai_suggestion", p.SourceMetadata);
            Assert.Equal(0.65, p.Confidence, 3);
            Assert.True(p.Confidence > plain.Confidence);
        }

        [Fact]
        public void Build_SuggestionNeverOverridesRuleEvidence_AppendsAndDeduplicates()
        {
            LocalModMetadata local = MedievalLocal();
            WorkshopMetadata workshop = MedievalWorkshop();
            ModProfile plain = ModProfileBuilder.Build(local, workshop);
            Assert.Contains("Knight", plain.MajorConcepts);

            var suggestion = new ProfileSuggestion
            {
                Genre = new List<string> { "sci-fi" },
                HistoricalEra = "未来",
                TechnologyLevel = "高科技",
                WorldSetting = "被覆盖的世界",
                SocialStructure = "被覆盖的社会",
                MilitarySystem = "被覆盖的军事",
                ReligiousSystem = "被覆盖的宗教",
                MajorConcepts = new List<string> { "Knight", "Realm", "knight", "Noble House" },
                SpecialTerminology = new List<string> { "Fief", "Liege" },
                TranslationStyle = "被覆盖的风格"
            };

            ModProfile p = ModProfileBuilder.Build(local, workshop, suggestion);

            Assert.Equal(new[] { "medieval" }, p.Genre);
            Assert.DoesNotContain("sci-fi", p.Genre);
            Assert.Contains("低技术", p.TechnologyLevel);
            Assert.DoesNotContain("高科技", p.TechnologyLevel);
            Assert.Equal("中世纪", p.HistoricalEra);
            Assert.Contains("中世纪", p.WorldSetting);
            Assert.DoesNotContain("被覆盖", p.WorldSetting);
            Assert.Contains("封建", p.SocialStructure);
            Assert.Contains("骑士", p.MilitarySystem);
            Assert.Equal(ModProfileBuilder.NeutralTranslationStyle, p.TranslationStyle);

            Assert.Equal(1, p.MajorConcepts.Count(c => string.Equals(c, "Knight", StringComparison.OrdinalIgnoreCase)));
            Assert.Contains("Knight", p.MajorConcepts);
            Assert.Contains("Realm", p.MajorConcepts);
            Assert.Contains("Noble House", p.MajorConcepts);
            Assert.Equal(new[] { "Fief", "Liege" }, p.SpecialTerminology);
            Assert.Equal(ModProfileBuilder.RulesWithSuggestionVersion, p.GeneratedBy);
            Assert.Contains("ai_suggestion", p.SourceMetadata);
            Assert.Equal(0.95, p.Confidence, 3); // 0.85 + suggestion 0.10
        }

        [Fact]
        public void Build_SuggestionWithoutChanges_DoesNotClaimAiSuggestion()
        {
            var suggestion = new ProfileSuggestion
            {
                // 中性规则下 Genre 为空，所以这个建议会被采用；改用等价的空建议测试“无贡献”。
                Genre = null,
                MajorConcepts = null,
                SpecialTerminology = null
            };

            ModProfile p = ModProfileBuilder.Build(NeutralLocal(), NeutralWorkshop(), suggestion);

            Assert.Equal("rules.v1", p.GeneratedBy);
            Assert.DoesNotContain("ai_suggestion", p.SourceMetadata);
            Assert.Equal(0.55, p.Confidence, 3);
        }

        [Fact]
        public void Build_SourceMetadata_UsesActualReadmeName_AndExtraDocs()
        {
            using (var ws = new TestWorkspace("ctx-builder"))
            {
                string root = ws.ModDir("test.builder.docs");
                ws.WriteModFile("test.builder.docs", "README.txt", "Some text.");
                ws.WriteModFile("test.builder.docs", "CHANGELOG.md", "change log");
                ws.WriteModFile("test.builder.docs", "GUIDE.md", "guide");

                var local = new LocalModMetadata
                {
                    RootDir = root,
                    PackageId = "test.builder.docs",
                    Name = "Doc Test",
                    Description = "A medieval mod about knights and manors.",
                    ReadmeText = "A medieval mod about knights, manors and fiefs.",
                    ChangelogText = "Version 1: knights and manors.",
                    ExtraDocuments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "GUIDE.md", "Guide to manors." } }
                };

                ModProfile p = ModProfileBuilder.Build(local, null);

                Assert.Contains("About.xml", p.SourceMetadata);
                Assert.Contains("README.txt", p.SourceMetadata);
                Assert.Contains("CHANGELOG.md", p.SourceMetadata);
                Assert.Contains("GUIDE.md", p.SourceMetadata);
                Assert.DoesNotContain("README.md", p.SourceMetadata);
                Assert.DoesNotContain("steam_workshop", p.SourceMetadata);
                Assert.Contains("medieval", p.Genre);
                // About .20 + README .15 + other docs .05 + rules .15
                Assert.Equal(0.55, p.Confidence, 3);
            }
        }

        [Fact]
        public void Build_FromRealMetadataReader_EndToEnd()
        {
            using (var ws = new TestWorkspace("ctx-builder-e2e"))
            {
                const string pkg = "test.builder.e2e";
                ws.WriteModFile(pkg, "About/About.xml",
                    "<ModMetaData><name>Manor Lords</name><author>Tester</author><packageId>" + pkg + "</packageId>" +
                    "<description>A medieval mod about knights, lords, manors and fiefs.</description></ModMetaData>");
                ws.WriteModFile(pkg, "README.md", "Raise knights and manage your medieval manor.");
                ws.WriteModFile(pkg, "Defs/Things.xml",
                    "<Defs><ThingDef><defName>KnightManor</defName><label>Knight Manor</label>" +
                    "<description>A manor held by a knight.</description></ThingDef></Defs>");
                string root = ws.ModDir(pkg);

                LocalModMetadata local = LocalModMetadataReader.Read(root, "1.7");
                Assert.NotNull(local);
                WorkspaceReached(local);

                ModProfile p = ModProfileBuilder.Build(local, MedievalWorkshop());

                Assert.Contains("medieval", p.Genre);
                Assert.Contains("低技术", p.TechnologyLevel);
                Assert.Contains("Knight", p.MajorConcepts);
                Assert.Contains("About.xml", p.SourceMetadata);
                Assert.Contains("README.md", p.SourceMetadata);
                Assert.Contains("steam_workshop", p.SourceMetadata);
                Assert.Contains("Defs", p.SourceMetadata);
                Assert.Contains("rules.genre_lexicon", p.SourceMetadata);
                Assert.Equal(0.85, p.Confidence, 3);
                Assert.Equal(local.SourceFingerprint, p.LocalFingerprint);
                Assert.Equal("Manor Lords", p.ModName);
            }
        }

        private static void WorkspaceReached(LocalModMetadata local)
        {
            Assert.Equal("A medieval mod about knights, lords, manors and fiefs.", local.Description);
            Assert.Contains("KnightManor", local.DefNameSamples.Keys);
        }

        [Fact]
        public void Build_TruncatesProfileEmbeddedText()
        {
            var local = new LocalModMetadata
            {
                PackageId = "test.builder.truncate",
                Name = "Truncate Test",
                Description = new string('D', 5000),
                ReadmeText = new string('R', 3000)
            };
            var workshop = new WorkshopMetadata { WorkshopId = "1", Title = "Truncate Test", Description = new string('W', 5000) };

            ModProfile p = ModProfileBuilder.Build(local, workshop);

            Assert.Equal(ModProfileBuilder.MaxDescriptionChars, p.Description.Length);
            Assert.Equal(ModProfileBuilder.MaxDescriptionChars, p.WorkshopDescription.Length);
            Assert.Equal(ModProfileBuilder.MaxReadmeExcerptChars, p.ReadmeExcerpt.Length);
        }

        [Fact]
        public void RuleLexicon_IsTransparent_WellFormedAndUniquePerRule()
        {
            Assert.Contains(ProfileRuleLexicon.GenreRules, r => r.Genre == "medieval");
            Assert.Contains(ProfileRuleLexicon.GenreRules, r => r.Genre == "sci-fi");
            Assert.Contains(ProfileRuleLexicon.GenreRules, r => r.Genre == "fantasy");
            Assert.Contains(ProfileRuleLexicon.GenreRules, r => r.Genre == "horror");
            Assert.Contains(ProfileRuleLexicon.GenreRules, r => r.Genre == "industrial");
            Assert.Contains(ProfileRuleLexicon.GenreRules, r => r.Genre == "modern");
            Assert.DoesNotContain(ProfileRuleLexicon.GenreRules, r => r.Genre == "neutral");

            foreach (ProfileGenreRule rule in ProfileRuleLexicon.GenreRules)
            {
                Assert.False(string.IsNullOrWhiteSpace(rule.Genre));
                Assert.Equal(rule.Genre, rule.Genre.ToLowerInvariant());
                AssertKeywords(rule.Keywords);
            }
            foreach (ProfileFieldRule rule in ProfileRuleLexicon.FieldRules)
            {
                Assert.False(string.IsNullOrWhiteSpace(rule.Field));
                Assert.False(string.IsNullOrWhiteSpace(rule.Value));
                Assert.False(string.IsNullOrWhiteSpace(ProfileRuleLexicon.GetFieldSource(rule.Field)));
                AssertKeywords(rule.Keywords);
            }
            foreach (ProfileConceptRule rule in ProfileRuleLexicon.ConceptRules)
            {
                Assert.False(string.IsNullOrWhiteSpace(rule.Concept));
                AssertKeywords(rule.Keywords);
            }

            Assert.Contains(ProfileRuleLexicon.ConceptRules, r => r.Concept == "Neural Interface" && r.Keywords.Contains("neural interface"));
            Assert.Contains(ProfileRuleLexicon.ConceptRules, r => r.Concept == "Quantum" && r.Keywords.Contains("quantum"));
            Assert.All(ProfileRuleLexicon.GenreRules, r => Assert.True(r.Keywords.Length >= 3));
        }

        private static void AssertKeywords(string[] keywords)
        {
            Assert.NotNull(keywords);
            Assert.NotEmpty(keywords);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string keyword in keywords)
            {
                Assert.False(string.IsNullOrWhiteSpace(keyword));
                Assert.Equal(keyword.Trim(), keyword);
                Assert.True(seen.Add(keyword), "词表内存在重复关键词: " + keyword);
            }
        }
    }
}
