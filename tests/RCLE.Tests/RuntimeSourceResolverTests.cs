using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Models;
using Rcle.Core.Runtime;
using Xunit;

namespace Rcle.Tests
{
    /// <summary>Tests for the runtime text -> source mod resolver (RcleSourceResolver).</summary>
    public class RuntimeSourceResolverTests
    {
        private static TranslationUnit Unit(TestWorkspace ws, string packageId, string key, string text)
        {
            return ws.MakeUnit(packageId, key, text);
        }

        [Fact]
        public void Resolve_ExactText_IsKnown_AndNormalizesWhitespaceAndCase()
        {
            using (var ws = new TestWorkspace())
            {
                var resolver = new RcleSourceResolver();
                resolver.AddUnits(new[]
                {
                    Unit(ws, "author.modA", "Greeting", "Hello world"),
                    Unit(ws, "author.modB", "Other", "Different text")
                });

                RcleSourceMatch match = resolver.Resolve("Hello world");
                Assert.True(match.IsKnown);
                Assert.False(match.IsAmbiguous);
                Assert.Equal("author.modA", match.PackageId);
                Assert.Equal(new[] { "author.modA" }, match.Candidates);
                Assert.Equal("exact", match.Reason);

                // trim + whitespace collapse + case-insensitive
                Assert.True(resolver.Resolve("   hello   WORLD \n").IsKnown);
                Assert.Equal("author.modA", resolver.Resolve("  HELLO   world  ").PackageId);
                Assert.Equal("author.modA", resolver.Resolve("Hello\tworld").PackageId);

                Assert.Equal("author.modB", resolver.Resolve("Different text").PackageId);

                // A text that only partially matches is NOT known (exact normalized match only).
                Assert.False(resolver.Resolve("Hello").IsKnown);
                Assert.False(resolver.Resolve("Hello world!").IsKnown);
            }
        }

        [Fact]
        public void Resolve_SameTextInTwoMods_IsAmbiguous_WithBothCandidates_AndNoPackageId()
        {
            using (var ws = new TestWorkspace())
            {
                var resolver = new RcleSourceResolver();
                resolver.AddUnits(new[]
                {
                    Unit(ws, "author.modB", "K1", "Shared text"),
                    Unit(ws, "author.modA", "K2", "Shared text"),
                    Unit(ws, "author.modA", "K3", "Shared TEXT"), // duplicate in the same mod must not add a candidate
                    Unit(ws, "author.modC", "K4", "Unique C text")
                });

                RcleSourceMatch match = resolver.Resolve("  shared   text ");
                Assert.False(match.IsKnown);
                Assert.True(match.IsAmbiguous);
                Assert.Null(match.PackageId);
                Assert.Equal("ambiguous", match.Reason);
                Assert.Equal(new[] { "author.modA", "author.modB" }, match.Candidates);

                // Adding the same single-mod text again does not turn it ambiguous.
                Assert.True(resolver.Resolve("Unique C text").IsKnown);
                Assert.Equal("author.modC", resolver.Resolve("Unique C text").PackageId);
                Assert.False(resolver.Resolve("Unique C text").IsAmbiguous);
            }
        }

        [Fact]
        public void Resolve_UnknownOrEmptyText_StaysUnknown_AndNeverGuesses()
        {
            using (var ws = new TestWorkspace())
            {
                var resolver = new RcleSourceResolver();
                resolver.AddUnits(new[]
                {
                    Unit(ws, "author.modA", "Greeting", "Hello world"),
                    Unit(ws, "author.modA", "Empty", "   "),
                    Unit(ws, "author.modA", "Null", null)
                });

                foreach (string text in new[] { "Not in any mod", "hello", null, "", "   \n\t " })
                {
                    RcleSourceMatch match = resolver.Resolve(text);
                    Assert.False(match.IsKnown, text ?? "<null>");
                    Assert.False(match.IsAmbiguous);
                    Assert.Null(match.PackageId);
                    Assert.NotNull(match.Candidates);
                    Assert.Empty(match.Candidates);
                    Assert.Equal("unknown", match.Reason);
                }

                // Empty/whitespace source texts are not indexed.
                Assert.False(new RcleSourceResolver().Resolve("anything").IsKnown);
            }
        }

        [Fact]
        public void ResolveFromHint_ExplicitHintIsAuthoritative_BlankIsUnknown_AndSpellingIsCanonicalized()
        {
            using (var ws = new TestWorkspace())
            {
                var resolver = new RcleSourceResolver();
                resolver.AddUnits(new[]
                {
                    Unit(ws, "author.modA", "Greeting", "Hello world"),
                    Unit(ws, "Author.ModB", "Other", "Other text")
                });

                RcleSourceMatch hint = resolver.ResolveFromHint("author.modA");
                Assert.True(hint.IsKnown);
                Assert.False(hint.IsAmbiguous);
                Assert.Equal("author.modA", hint.PackageId);
                Assert.Equal(new[] { "author.modA" }, hint.Candidates);
                Assert.Equal("hint", hint.Reason);

                // Case-insensitive hint resolves to the canonical package id from the indexed units.
                RcleSourceMatch canonical = resolver.ResolveFromHint("  author.modb  ");
                Assert.True(canonical.IsKnown);
                Assert.Equal("Author.ModB", canonical.PackageId);

                // An explicit hint wins even if the text was never indexed (not ambiguous, not unknown).
                RcleSourceMatch explicitUnknown = resolver.ResolveFromHint("some.other.mod");
                Assert.True(explicitUnknown.IsKnown);
                Assert.False(explicitUnknown.IsAmbiguous);
                Assert.Equal("some.other.mod", explicitUnknown.PackageId);

                foreach (string blank in new[] { null, "", "   ", "\t\n" })
                {
                    RcleSourceMatch unknown = resolver.ResolveFromHint(blank);
                    Assert.False(unknown.IsKnown);
                    Assert.False(unknown.IsAmbiguous);
                    Assert.Null(unknown.PackageId);
                    Assert.Empty(unknown.Candidates);
                    Assert.Equal("unknown", unknown.Reason);
                }

                // A hint does not add anything to the text index.
                Assert.Equal("author.modA", resolver.Resolve("Hello world").PackageId);
                Assert.False(resolver.Resolve("Some other text that was never indexed").IsKnown);
            }
        }

        [Fact]
        public void AddUnits_IgnoresNullUnitsAndNullCollections_AndResolverIsThreadSafeForConcurrentResolve()
        {
            var resolver = new RcleSourceResolver();
            resolver.AddUnits(null);
            resolver.AddUnits(new TranslationUnit[] { null });
            resolver.AddUnits(new[]
            {
                new TranslationUnit { ModPackageId = "p.mod", SourceText = "Concurrent shared text" },
                new TranslationUnit { ModPackageId = null, SourceText = "No package text" },
                new TranslationUnit { ModPackageId = "  ", SourceText = "Blank package text" },
                new TranslationUnit { ModPackageId = "p.mod", SourceText = "Concurrent shared text" }
            });

            Assert.True(resolver.Resolve("Concurrent shared text").IsKnown);
            Assert.Equal("p.mod", resolver.Resolve("Concurrent shared text").PackageId);
            Assert.False(resolver.Resolve("No package text").IsKnown);
            Assert.False(resolver.Resolve("Blank package text").IsKnown);

            // Concurrent readers with one writer: no exceptions and consistent results.
            var resolved = new System.Collections.Concurrent.ConcurrentBag<RcleSourceMatch>();
            var hinted = new System.Collections.Concurrent.ConcurrentBag<RcleSourceMatch>();
            System.Threading.Tasks.Parallel.For(0, 200, i =>
            {
                if (i == 100) resolver.AddUnits(new[] { new TranslationUnit { ModPackageId = "q.mod", SourceText = "Late added text" } });
                resolved.Add(resolver.Resolve("Concurrent shared text"));
                hinted.Add(resolver.ResolveFromHint("p.mod"));
            });
            Assert.Equal(200, resolved.Count);
            Assert.All(resolved, r =>
            {
                Assert.True(r.IsKnown);
                Assert.Equal("p.mod", r.PackageId);
                Assert.False(r.IsAmbiguous);
            });
            Assert.All(hinted, r =>
            {
                Assert.True(r.IsKnown);
                Assert.Equal("p.mod", r.PackageId);
            });
            Assert.Equal("q.mod", resolver.Resolve("Late added text").PackageId);
        }
    }
}
