// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using Rcle.Core.Models;
using Rcle.Core.Protocol;
using Rcle.Core.Util;

namespace Rcle.Tests
{
    /// <summary>Shared builders for protocol/transport tests. Pure model data; no I/O, no network.</summary>
    internal static class ProtocolFixtures
    {
        public const string MedievalPackageId = "rcle.test.medieval";
        public const string SciFiPackageId = "rcle.test.scifi";
        public const string ParserBatchId = "batch_parser_001";
        public const string TransportBatchId = "batch_transport_001";

        public static ModProfile MedievalProfile()
        {
            return new ModProfile
            {
                PackageId = MedievalPackageId,
                ModName = "River Lords",
                Author = "RCLE Test Author",
                ModVersion = "1.2.3",
                WorkshopId = "987654321",
                Genre = new List<string> { "Medieval" },
                HistoricalEra = "High Middle Ages",
                TechnologyLevel = "Medieval",
                WorldSetting = "A feudal river kingdom of oath-bound lords",
                SocialStructure = "Feudal hierarchy with river lords and sworn knights",
                MilitarySystem = "Knights, levies and river patrols",
                ReligiousSystem = "River temple oaths",
                MajorConcepts = new List<string> { "River oath", "Bridge wardenship" },
                Factions = new List<string> { "River Lords" },
                TranslationStyle = "Formal, concise, chronicle-like",
                Description = "Medieval fixture profile used only by protocol tests."
            };
        }

        public static ModProfile SciFiProfile()
        {
            return new ModProfile
            {
                PackageId = SciFiPackageId,
                ModName = "Orbital Foundry",
                Author = "RCLE Test Author",
                ModVersion = "2.0.0",
                WorkshopId = "123123123",
                Genre = new List<string> { "Science fiction" },
                HistoricalEra = "Far future colony era",
                TechnologyLevel = "Space age",
                WorldSetting = "Orbital stations above a dead world",
                SocialStructure = "Corporate crews under a station charter",
                MilitarySystem = "Fleet marines and security drones",
                TranslationStyle = "Technical and terse",
                MajorConcepts = new List<string> { "Orbital foundry", "Hull lattice" },
                Description = "Space-age fixture profile used only by protocol tests."
            };
        }

        public static GlossaryTerm Term(string source, string target, string senseId, string status, string definition = "", string domain = "", string usageCondition = "")
        {
            return new GlossaryTerm
            {
                TermId = "t_" + source + "_" + senseId,
                ModPackageId = MedievalPackageId,
                SourceTerm = source,
                TargetTerm = target,
                SenseId = senseId,
                Definition = definition,
                Domain = domain,
                UsageCondition = usageCondition,
                Examples = new List<string>(),
                SourceEvidence = new List<string>(),
                Confidence = 0.95,
                Status = status
            };
        }

        public static GlossaryTerm OrderCommandTerm()
        {
            return Term("Order", "命令", "order_command", GlossaryStatuses.Locked,
                "A directive given to a colonist or soldier.", "military",
                "Use when the text refers to a command or instruction.");
        }

        public static GlossaryTerm OrderMerchantTerm()
        {
            return Term("Order", "订单", "order_trade", GlossaryStatuses.Approved,
                "A purchase request from a trader.", "trade",
                "Use when the text refers to buying or selling goods.");
        }

        public static GlossaryTerm KnightTerm()
        {
            return Term("Knight", "骑士", "knight_rank", GlossaryStatuses.Locked,
                "A mounted warrior of noble rank.", "military",
                "Use for the noble warrior estate.");
        }

        public static GlossaryTerm DeprecatedTerm()
        {
            return Term("OldTerm", "旧词", "old_term", GlossaryStatuses.Deprecated,
                "No longer used.", "legacy", "Never use.");
        }

        public static GlossaryTerm UnmatchedTerm()
        {
            return Term("Zorblax", "佐布拉克斯", "zorblax_being", GlossaryStatuses.Candidate,
                "A fixture-only invented being.", "lore", "Only if Zorblax appears.");
        }

        /// <summary>Selected terms in a deliberate order, including one Deprecated term that the builder must skip.</summary>
        public static List<GlossaryTerm> SelectedTerms()
        {
            return new List<GlossaryTerm>
            {
                OrderCommandTerm(),
                OrderMerchantTerm(),
                KnightTerm(),
                DeprecatedTerm(),
                UnmatchedTerm()
            };
        }

        public static GlossaryDocument MakeGlossary(string packageId, int version, IEnumerable<GlossaryTerm> terms = null)
        {
            var doc = new GlossaryDocument
            {
                ModPackageId = packageId,
                Version = version,
                Terms = terms != null ? new List<GlossaryTerm>(terms) : new List<GlossaryTerm>()
            };
            return doc;
        }

        public static TranslationUnit MakeUnit(
            string id,
            string sourceText,
            string defType = "ThingDef",
            string defName = null,
            string field = "description",
            string fieldPath = null,
            string surroundingContext = null,
            Dictionary<string, string> neighbourFields = null,
            string parentDef = "BaseFixture",
            string sourceFile = "Defs/Fixture.xml",
            string sourceKind = TranslationKinds.Defs)
        {
            string resolvedDefName = defName ?? id;
            string resolvedField = field ?? "description";
            if (neighbourFields == null)
            {
                neighbourFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "label", "Label of " + id },
                    { "description", "Description of " + id }
                };
            }
            return new TranslationUnit
            {
                Id = id,
                ModPackageId = MedievalPackageId,
                SourceKind = sourceKind,
                Key = resolvedDefName + "." + resolvedField,
                DefType = defType,
                DefName = resolvedDefName,
                Field = resolvedField,
                FieldPath = fieldPath ?? resolvedField,
                SourceFile = sourceFile,
                SourceLanguage = "English",
                SourceText = sourceText,
                SurroundingContext = surroundingContext ?? ("Surrounding context for " + id),
                NeighbourFields = neighbourFields,
                ParentDef = parentDef,
                OccurrenceIndex = 0,
                SourceHash = RcleHashing.Sha256Hex(sourceText ?? "")
            };
        }

        /// <summary>Units used to verify request construction (term hints, context fields, order).</summary>
        public static List<TranslationUnit> MakeRequestUnits()
        {
            var units = new List<TranslationUnit>();
            units.Add(MakeUnit(
                "u_order_cmd",
                "Order: hold the bridge at dawn.",
                "JobDef", "HoldBridge", "description", "description",
                "JobDef HoldBridge: a military command to defend the bridge at dawn.",
                new Dictionary<string, string> { { "label", "Hold the Bridge" }, { "description", "A military order for the defenders." } },
                "BaseJob"));
            units.Add(MakeUnit(
                "u_order_trade",
                "Place an order with the caravan master.",
                "IncidentDef", "CaravanOrder", "letterText", "letterText",
                "IncidentDef CaravanOrder: a trade request from a passing caravan.",
                new Dictionary<string, string> { { "label", "Caravan Order" }, { "letterText", "A trader offers goods for sale." } },
                "BaseIncident"));
            units.Add(MakeUnit(
                "u_knight",
                "The KNIGHT swears to protect the river crossing.",
                "PawnKindDef", "RiverKnight", "label", "label",
                "PawnKindDef RiverKnight: a mounted warrior of the river lords.",
                new Dictionary<string, string> { { "label", "River Knight" }, { "description", "A knight sworn to the river lords." } },
                "BasePawnKind"));
            units.Add(MakeUnit(
                "u_plain",
                "A quiet morning over the valley.",
                "WeatherDef", "QuietMorning", "description", "description",
                "WeatherDef QuietMorning: peaceful valley weather.",
                new Dictionary<string, string> { { "label", "Quiet Morning" } },
                "BaseWeather"));
            return units;
        }

        /// <summary>Units used by parser tests; source texts contain the protected syntax variants.</summary>
        public static List<TranslationUnit> MakeParserUnits()
        {
            var units = new List<TranslationUnit>();
            units.Add(MakeUnit("u_attack", "Attack", "VerbDef", "AttackVerb", "label", "label"));
            units.Add(MakeUnit("u_colonist", "Colonist {0} died.", "LetterDef", "ColonistDied", "description", "description"));
            units.Add(MakeUnit("u_colour", "Pawn [PAWN_nameDef] has <color=red>health</color>.", "HediffDef", "PawnHealth", "description", "description"));
            units.Add(MakeUnit("u_rule", "r_deityType->[name1] of [name2]", "RulePackDef", "DeityRule", "rulesStrings", "rulesStrings.0"));
            units.Add(MakeUnit("u_caravan", "The caravan has arrived.", "LetterDef", "CaravanArrived", "description", "description"));
            return units;
        }

        public static RcleBatchRequest MakeParserRequest(IList<TranslationUnit> units = null, string targetLanguageCode = "zh-CN")
        {
            var profile = MedievalProfile();
            var terms = new List<GlossaryTerm> { OrderCommandTerm(), OrderMerchantTerm(), KnightTerm() };
            var glossary = MakeGlossary(MedievalPackageId, 2, terms);
            var builder = new RcleRequestBuilder("Parser Fixture Modpack", targetLanguageCode);
            return builder.Build(profile, glossary, terms, units ?? MakeParserUnits(), ParserBatchId, 0, 1, true);
        }

        public static RcleBatchRequest MakeTransportRequest()
        {
            var profile = MedievalProfile();
            var selected = SelectedTerms();
            var glossary = MakeGlossary(MedievalPackageId, 4, selected);
            var builder = new RcleRequestBuilder("Transport Fixture Modpack", "zh-CN");
            return builder.Build(profile, glossary, selected, MakeRequestUnits(), TransportBatchId, 1, 3, false);
        }
    }
}
