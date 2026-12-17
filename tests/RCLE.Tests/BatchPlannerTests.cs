using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Batching;
using Rcle.Core.Models;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class BatchPlannerTests
    {
        private static TranslationUnit Keyed(string key, string text, string file = "Languages/English/Keyed/Test.xml")
        {
            return new TranslationUnit
            {
                Id = "u_" + RcleHashing.ShortHex("pkg|" + key, 16),
                ModPackageId = "pkg",
                SourceKind = TranslationKinds.Keyed,
                Key = key,
                Field = key,
                FieldPath = key,
                SourceFile = file,
                SourceText = text,
                SourceHash = RcleHashing.Sha256Hex(text)
            };
        }

        private static TranslationUnit Def(string defName, string field, string text, string path = "Defs/Things.xml")
        {
            return new TranslationUnit
            {
                Id = "u_" + RcleHashing.ShortHex("pkg|" + defName + "|" + field, 16),
                ModPackageId = "pkg",
                SourceKind = TranslationKinds.Defs,
                Key = defName + "." + field,
                DefType = "ThingDef",
                DefName = defName,
                Field = field,
                FieldPath = field,
                SourceFile = path,
                SourceText = text,
                SourceHash = RcleHashing.Sha256Hex(text)
            };
        }

        [Fact]
        public void Planner_GroupsSameDef_AndKeepsLabelBeforeDescriptionAdjacent()
        {
            var units = new List<TranslationUnit>
            {
                Def("A", "description", "A description here."),
                Def("A", "label", "A Label"),
                Def("B", "description", "B description here."),
                Def("B", "label", "B Label"),
                Keyed("Key1", "Keyed one"),
                Def("A", "labelShort", "A Short")
            };
            var planner = new BatchPlanner(new ModelBudget { ContextWindow = 100000, MaxOutputTokens = 4000 });
            var plans = planner.Plan(units, 500);
            Assert.Single(plans);
            var items = plans[0].Items;
            Assert.Equal(6, items.Count);
            // First group A: label, labelShort, description; then B: label, description; then the keyed unit.
            Assert.Equal(new[] { "A.label", "A.labelShort", "A.description", "B.label", "B.description", "Key1" }, items.Select(i => i.Key).ToArray());
            Assert.True(plans[0].EstimatedInputTokens <= planner.Budget.UsableInputTokens);
            Assert.False(plans[0].IsSplitDef);
        }

        [Fact]
        public void Planner_UsesModelBudget_DifferentContextWindowsProduceDifferentBatchSizes()
        {
            var units = new List<TranslationUnit>();
            for (int i = 0; i < 80; i++)
            {
                units.Add(Keyed("k" + i.ToString("000"), "This is a moderately long interface sentence number " + i + " describing a settlement event."));
            }
            var smallBudget = new ModelBudget { ContextWindow = 2500, MaxOutputTokens = 600, SafetyMarginTokens = 200 };
            var largeBudget = new ModelBudget { ContextWindow = 12000, MaxOutputTokens = 1200, SafetyMarginTokens = 300 };
            var smallPlans = new BatchPlanner(smallBudget).Plan(units, 400);
            var largePlans = new BatchPlanner(largeBudget).Plan(units, 400);

            Assert.True(smallPlans.Count > largePlans.Count, "small context must produce more batches");
            Assert.True(smallPlans[0].Items.Count < largePlans[0].Items.Count, "small context must produce smaller batches");
            Assert.True(largePlans.Count >= 1);
            Assert.Equal(80, smallPlans.Sum(p => p.Items.Count));
            Assert.Equal(80, largePlans.Sum(p => p.Items.Count));
            foreach (var p in smallPlans)
            {
                Assert.True(p.EstimatedInputTokens <= smallBudget.UsableInputTokens, "estimated input " + p.EstimatedInputTokens + " > " + smallBudget.UsableInputTokens);
                Assert.True(p.EstimatedOutputTokens <= smallBudget.MaxOutputTokens);
            }
            // Deterministic: planning again gives the same batch ids and item ids.
            var again = new BatchPlanner(smallBudget).Plan(units, 400);
            Assert.Equal(smallPlans.Select(p => p.BatchId), again.Select(p => p.BatchId));
            Assert.Equal(smallPlans[0].Items.Select(i => i.Id), again[0].Items.Select(i => i.Id));
        }

        [Fact]
        public void Planner_RespectsMaxItemsPerBatch_AndExtraGlossaryTokens()
        {
            var units = new List<TranslationUnit>();
            for (int i = 0; i < 12; i++) units.Add(Keyed("k" + i.ToString("000"), "Item " + i));
            var budget = new ModelBudget { ContextWindow = 100000, MaxOutputTokens = 4000, MaxItemsPerBatch = 5 };
            var plans = new BatchPlanner(budget).Plan(units, 500);
            Assert.Equal(3, plans.Count);
            Assert.Equal(new[] { 5, 5, 2 }, plans.Select(p => p.Items.Count).ToArray());
            Assert.Equal("batch_001", plans[0].BatchId);
            Assert.Equal("batch_003", plans[2].BatchId);

            // Large glossary overhead reduces the number of items per batch.
            var budget2 = new ModelBudget { ContextWindow = 3200, MaxOutputTokens = 1200, SafetyMarginTokens = 100 };
            var withoutGlossary = new BatchPlanner(budget2).Plan(units, 300);
            var withGlossary = new BatchPlanner(budget2).Plan(units, 300, 1300);
            Assert.True(withGlossary[0].Items.Count < withoutGlossary[0].Items.Count);
            foreach (var p in withGlossary)
            {
                Assert.True(p.EstimatedInputTokens <= budget2.UsableInputTokens);
            }
        }

        [Fact]
        public void Planner_SplitsDefOnlyWhenNecessary_AndMarksSplitDef()
        {
            var units = new List<TranslationUnit>();
            units.Add(Def("Big", "label", "Big Machine"));
            units.Add(Def("Big", "description", "A short description of the big machine."));
            for (int i = 0; i < 30; i++)
            {
                units.Add(Def("Big", "extra" + i.ToString("00"), "This is a long detail line number " + i + " that takes a good amount of tokens to describe the machine behaviour in detail."));
            }
            var budget = new ModelBudget { ContextWindow = 2100, MaxOutputTokens = 700, SafetyMarginTokens = 100 };
            var plans = new BatchPlanner(budget).Plan(units, 300);
            Assert.True(plans.Count > 1);
            Assert.True(plans[0].IsSplitDef);
            Assert.Equal("label", plans[0].Items[0].Field);
            Assert.Equal("description", plans[0].Items[1].Field);
            Assert.Equal(32, plans.Sum(p => p.Items.Count));
            Assert.All(plans, p => Assert.All(p.Items, i => Assert.Equal("Big", i.DefName)));
        }
    }
}
