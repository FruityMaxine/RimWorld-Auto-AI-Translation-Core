using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Rcle.Core.Context;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;
using Xunit.Abstractions;

namespace Rcle.Tests
{
    public class PerformanceTests
    {
        private readonly ITestOutputHelper _output;
        public PerformanceTests(ITestOutputHelper output) { _output = output; }

        private static void WriteMod(string modsRoot, int index)
        {
            string pkg = "perf.mod" + index.ToString("0000");
            string dir = Path.Combine(modsRoot, pkg);
            Directory.CreateDirectory(Path.Combine(dir, "About"));
            Directory.CreateDirectory(Path.Combine(dir, "Defs"));
            Directory.CreateDirectory(Path.Combine(dir, "Languages", "English", "Keyed"));
            File.WriteAllText(Path.Combine(dir, "About", "About.xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><ModMetaData><name>Perf Mod " + index +
                "</name><author>Perf</author><packageId>" + pkg +
                "</packageId><description>Medieval settlement with lords, knights and manors.</description><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>",
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, "README.md"),
                "# Perf Mod " + index + "\nAdds a medieval manor, a knight and a lord for performance testing.\n",
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, "LoadFolders.xml"),
                "<loadFolders><v1.7><li>/</li><li>1.7</li></v1.7></loadFolders>", new UTF8Encoding(false));
            string defs = "<Defs><ThingDef><defName>PerfBuilding" + index + "</defName><label>Manor " + index +
                          "</label><description>A fortified medieval manor of lord " + index +
                          " with a stone keep and a small garrison.</description></ThingDef>" +
                          "<ThingDef><defName>PerfItem" + index + "</defName><label>Knight Banner " + index +
                          "</label><description>A banner carried by a knight of the order.</description></ThingDef></Defs>";
            File.WriteAllText(Path.Combine(dir, "Defs", "Things.xml"), defs, new UTF8Encoding(false));
            string keyed = "<LanguageData><PerfKeyA" + index + ">Welcome to the manor, traveller.</PerfKeyA" + index + ">" +
                           "<PerfKeyB" + index + ">The knight guards the gate.</PerfKeyB" + index + ">" +
                           "<PerfKeyC" + index + ">The lord will see you now.</PerfKeyC" + index + ">" +
                           "<PerfKeyD" + index + ">A faithful squire lights the hearth.</PerfKeyD" + index + "></LanguageData>";
            File.WriteAllText(Path.Combine(dir, "Languages", "English", "Keyed", "Keys.xml"), keyed, new UTF8Encoding(false));
        }

        [Fact]
        public void ScanScale_100_500_1500Mods_ReportsRealTimingsAndMemory()
        {
            const int maxMods = 1500;
            using (var ws = new TestWorkspace("rcle-perf"))
            {
                string modsRoot = ws.ModsRoot;
                Directory.CreateDirectory(modsRoot);
                var genSw = Stopwatch.StartNew();
                for (int i = 0; i < maxMods; i++) WriteMod(modsRoot, i);
                genSw.Stop();
                _output.WriteLine("Generated {0} mods (6 files each) in {1} ms", maxMods, genSw.ElapsedMilliseconds);

                int[] counts = { 100, 500, 1500 };
                foreach (int n in counts)
                {
                    var sw = Stopwatch.StartNew();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    long memBefore = GC.GetTotalMemory(false);

                    var metaSw = Stopwatch.StartNew();
                    var profiles = new List<ModProfile>(n);
                    for (int i = 0; i < n; i++)
                    {
                        string pkg = "perf.mod" + i.ToString("0000");
                        string dir = Path.Combine(modsRoot, pkg);
                        var meta = LocalModMetadataReader.Read(dir, "1.7");
                        var profile = ModProfileBuilder.Build(meta, null, null, "1.7");
                        profiles.Add(profile);
                    }
                    metaSw.Stop();

                    var scanSw = Stopwatch.StartNew();
                    var allUnits = new List<TranslationUnit>();
                    string firstScanInfo = "";
                    for (int i = 0; i < n; i++)
                    {
                        string pkg = "perf.mod" + i.ToString("0000");
                        string dir = Path.Combine(modsRoot, pkg);
                        var scan = ModUnitScanner.Scan(dir, pkg, new ModScanOptions { GameVersion = "1.7", SourceLanguage = "English", TargetLanguageFolder = "ChineseSimplified" });
                        if (i == 0) firstScanInfo = "firstKeyed=" + scan.KeyedCount + " firstDefs=" + scan.DefCount + " warn=" + string.Join("|", scan.Warnings ?? new List<string>());
                        allUnits.AddRange(scan.Units);
                    }
                    scanSw.Stop();
                    _output.WriteLine("  " + firstScanInfo);

                    long memAfter = GC.GetTotalMemory(false);
                    string dataRoot = Path.Combine(ws.Root, "data-" + n);
                    var store = new RcleStore(dataRoot);
                    var saveSw = Stopwatch.StartNew();
                    int idx = 0;
                    for (int i = 0; i < n; i++)
                    {
                        string pkg = "perf.mod" + i.ToString("0000");
                        store.SaveModMeta(pkg, "Perf Mod " + i, Path.Combine(modsRoot, pkg));
                        int perMod = allUnits.Count / n;
                        store.SaveUnits(pkg, allUnits.GetRange(idx, perMod));
                        idx += perMod;
                    }
                    saveSw.Stop();

                    var statsSw = Stopwatch.StartNew();
                    var stats = new RcleStatsService(store).GetModpackStats("zh-CN");
                    statsSw.Stop();

                    var querySw = Stopwatch.StartNew();
                    if (allUnits.Count > 0)
                    {
                        var sampleUnit = allUnits[0];
                        store.SaveModMeta(sampleUnit.ModPackageId, "Perf Mod 0", "");
                        string reason;
                        store.AcceptAiTranslation(new TranslationRecord
                        {
                            ModPackageId = sampleUnit.ModPackageId,
                            UnitId = sampleUnit.Id,
                            TargetLanguage = "zh-CN",
                            SourceHash = sampleUnit.SourceHash,
                            SourceText = sampleUnit.SourceText,
                            Translation = "测试译文",
                            State = TranslationStates.Ai
                        }, out reason);
                        for (int i = 0; i < 10000; i++)
                        {
                            var rec = store.GetEffectiveRecord(sampleUnit.ModPackageId, sampleUnit.Id, "zh-CN");
                            Assert.NotNull(rec);
                        }
                    }
                    querySw.Stop();

                    _output.WriteLine("N={0} | metadata+profile={1} ms | scan={2} ms | units={3} | saveUnits+meta={4} ms | stats={5} ms | 10k queries={6} ms | memDelta={7:0.0} MB | stats mods={8} translated={9} coverage={10:0.0%} | titles={11}",
                        n, metaSw.ElapsedMilliseconds, scanSw.ElapsedMilliseconds, allUnits.Count, saveSw.ElapsedMilliseconds, statsSw.ElapsedMilliseconds, querySw.ElapsedMilliseconds,
                        (memAfter - memBefore) / (1024.0 * 1024.0), stats.Mods, stats.UnitsTranslated, stats.Coverage, profiles.Count);

                    Assert.Equal(n, profiles.Count);
                    Assert.Equal(n * 8, allUnits.Count); // 2 defs x (label+description) + 4 keyed
                    Assert.Equal(n, stats.Mods);
                    Assert.Equal(n * 8, stats.UnitsTotal);
                    Assert.True(metaSw.Elapsed.TotalSeconds < 60, "metadata scan too slow for " + n + " mods");
                    Assert.True(scanSw.Elapsed.TotalSeconds < 90, "unit scan too slow for " + n + " mods");
                    Assert.True(saveSw.Elapsed.TotalSeconds < 90, "store save too slow for " + n + " mods");
                }
            }
        }
    }
}
