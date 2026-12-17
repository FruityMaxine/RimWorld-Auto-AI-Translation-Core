using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rcle.Core.Export;
using Rcle.Core.Models;
using Xunit;

namespace Rcle.Tests
{
    /// <summary>Tests for the read-only language pack validator (RclePackValidator).</summary>
    public class ExportPackValidatorTests
    {
        private const string GoodAbout = "<ModMetaData><name>RCLE AI Translation Pack</name><author>RCLE</author><packageId>AITranslation.Pack</packageId><description>test</description><supportedVersions><li>1.5</li><li>1.6</li><li>1.7</li></supportedVersions></ModMetaData>";

        private static void WriteAbout(TestWorkspace ws, string content = GoodAbout)
        {
            ws.WriteFile("AI_Pack/About/About.xml", content);
        }

        private static string LangDir(TestWorkspace ws)
        {
            return Path.Combine(ws.PackRoot, "Languages", "ChineseSimplified");
        }

        private static string LangFile(TestWorkspace ws, string relativeToLanguageDir)
        {
            return ws.WriteFile("AI_Pack/Languages/ChineseSimplified/" + relativeToLanguageDir.Replace('\\', '/'), "");
        }

        private static void PutLangFile(TestWorkspace ws, string relativeToLanguageDir, string content)
        {
            string path = Path.Combine(LangDir(ws), relativeToLanguageDir.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content, new System.Text.UTF8Encoding(false));
        }

        [Fact]
        public void Validate_WriterOutput_Passes_AndValidateLanguageDirectory_WorksWithoutAbout()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                var keyed1 = ws.MakeUnit("pack.mod", "Greeting", "Hello");
                keyed1.SourceFile = "Languages/English/Keyed/Keys.xml";
                var keyed2 = ws.MakeUnit("pack.mod", "Farewell", "Goodbye");
                keyed2.SourceFile = "Languages/English/Keyed/Keys.xml";
                var def = ws.MakeUnit("pack.mod", "NeuralStack.label", "Neural Stack", "u_def_1");
                def.SourceKind = TranslationKinds.Defs;
                def.DefType = "ThingDef";
                def.DefName = "NeuralStack";
                def.Field = "label";
                def.FieldPath = "label";
                def.SourceFile = "Defs/ThingDef.xml";

                var result = writer.Write("pack.mod", "Pack", new[] { keyed1, keyed2, def },
                    new[] { ws.MakeRecord(keyed1, "你好"), ws.MakeRecord(keyed2, "再见"), ws.MakeRecord(def, "神经栈") });
                Assert.Empty(result.Errors);

                var report = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(report.IsValid, string.Join("; ", report.Errors));
                Assert.Empty(report.Errors);
                Assert.Empty(report.Warnings);
                Assert.Equal(2, report.FileCount);
                Assert.Equal(3, report.KeyCount);

                var langReport = RclePackValidator.ValidateLanguageDirectory(LangDir(ws));
                Assert.True(langReport.IsValid, string.Join("; ", langReport.Errors));
                Assert.Equal(2, langReport.FileCount);
                Assert.Equal(3, langReport.KeyCount);

                // Default folder argument is ChineseSimplified.
                Assert.True(RclePackValidator.Validate(ws.PackRoot).IsValid);
                // A different target language folder is not present.
                var otherFolder = RclePackValidator.Validate(ws.PackRoot, "ChineseTraditional");
                Assert.False(otherFolder.IsValid);
                Assert.Contains(otherFolder.Errors, e => e.Contains("missingLanguageDirectory"));
            }
        }

        [Fact]
        public void Validate_MissingOrBrokenAbout_IsError_ButLanguageFilesAreStillChecked()
        {
            using (var ws = new TestWorkspace())
            {
                PutLangFile(ws, "Keyed/Keys.xml", "<LanguageData><Greeting>你好</Greeting></LanguageData>");
                var missing = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(missing.IsValid);
                Assert.Contains(missing.Errors, e => e.StartsWith("missingAbout:", StringComparison.Ordinal));
                Assert.Equal(1, missing.FileCount);
                Assert.Equal(1, missing.KeyCount);

                WriteAbout(ws, "<ModMetaData><name>unterminated");
                var broken = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(broken.IsValid);
                Assert.Contains(broken.Errors, e => e.StartsWith("aboutXmlUnreadable:", StringComparison.Ordinal));
                Assert.Equal(1, broken.FileCount);

                // A well-formed but non-ModMetaData root is only a warning.
                WriteAbout(ws, "<SomethingElse/>");
                var odd = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(odd.IsValid, string.Join("; ", odd.Errors));
                Assert.Contains(odd.Warnings, w => w.StartsWith("aboutUnexpectedRoot:", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void Validate_BadXml_WrongRoot_AndInvalidKey_AreErrors()
        {
            using (var ws = new TestWorkspace())
            {
                WriteAbout(ws);
                PutLangFile(ws, "Keyed/Good.xml", "<LanguageData><Greeting>你好</Greeting></LanguageData>");

                // Malformed XML: parse error, file still counted, bad file contributes no keys.
                PutLangFile(ws, "Keyed/Broken.xml", "<LanguageData><Greeting>你好</LanguageData>");
                var badXml = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(badXml.IsValid);
                Assert.Contains(badXml.Errors, e => e.StartsWith("xmlParseFailed:", StringComparison.Ordinal) && e.Contains("Broken.xml"));
                Assert.Equal(2, badXml.FileCount);
                Assert.Equal(1, badXml.KeyCount);
                File.Delete(Path.Combine(LangDir(ws), "Keyed", "Broken.xml"));

                // Wrong root element.
                PutLangFile(ws, "Keyed/WrongRoot.xml", "<NotLanguageData><Greeting>你好</Greeting></NotLanguageData>");
                var wrongRoot = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(wrongRoot.IsValid);
                Assert.Contains(wrongRoot.Errors, e => e.StartsWith("invalidRoot:", StringComparison.Ordinal) && e.Contains("WrongRoot.xml"));
                Assert.Equal(2, wrongRoot.FileCount);
                Assert.Equal(1, wrongRoot.KeyCount);
                File.Delete(Path.Combine(LangDir(ws), "Keyed", "WrongRoot.xml"));

                // Well-formed XML element name that is not a valid RCLE/RimWorld translation key.
                PutLangFile(ws, "Keyed/BadKey.xml", "<LanguageData><坏键>译文</坏键><Good.Key>好的</Good.Key></LanguageData>");
                var badKey = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(badKey.IsValid);
                Assert.Contains(badKey.Errors, e => e.StartsWith("invalidKey:", StringComparison.Ordinal) && e.Contains("BadKey.xml"));
                Assert.Equal(3, badKey.KeyCount);

                // Remove the bad file: only the good pack remains valid.
                File.Delete(Path.Combine(LangDir(ws), "Keyed", "BadKey.xml"));
                var good = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(good.IsValid, string.Join("; ", good.Errors));
                Assert.Equal(1, good.FileCount);
                Assert.Equal(1, good.KeyCount);
            }
        }

        [Fact]
        public void Validate_DuplicateKeys_SameFileIsError_AcrossFilesIsWarning()
        {
            using (var ws = new TestWorkspace())
            {
                WriteAbout(ws);

                PutLangFile(ws, "Keyed/Dup.xml", "<LanguageData><Greeting>甲</Greeting><Greeting>乙</Greeting><Other>丙</Other></LanguageData>");
                var sameFile = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(sameFile.IsValid);
                Assert.Contains(sameFile.Errors, e => e.StartsWith("duplicateKey:", StringComparison.Ordinal) && e.Contains("Dup.xml") && e.Contains("Greeting"));
                Assert.Equal(3, sameFile.KeyCount);
                File.Delete(Path.Combine(LangDir(ws), "Keyed", "Dup.xml"));

                PutLangFile(ws, "Keyed/A.xml", "<LanguageData><Greeting>甲</Greeting></LanguageData>");
                PutLangFile(ws, "Keyed/B.xml", "<LanguageData><Greeting>乙</Greeting><Second>丁</Second></LanguageData>");
                var acrossFiles = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(acrossFiles.IsValid, string.Join("; ", acrossFiles.Errors));
                Assert.Empty(acrossFiles.Errors);
                Assert.Contains(acrossFiles.Warnings, w => w.StartsWith("duplicateKeyAcrossFiles:", StringComparison.Ordinal) && w.Contains("Greeting"));
                Assert.Equal(2, acrossFiles.FileCount);
                Assert.Equal(3, acrossFiles.KeyCount);

                // A key repeated in three files still only needs a warning, not an error.
                PutLangFile(ws, "DefInjected/ThingDef/C.xml", "<LanguageData><Greeting>丙</Greeting></LanguageData>");
                var acrossThree = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(acrossThree.IsValid, string.Join("; ", acrossThree.Errors));
                Assert.True(acrossThree.Warnings.Count(w => w.StartsWith("duplicateKeyAcrossFiles:", StringComparison.Ordinal)) >= 2);
            }
        }

        [Fact]
        public void Validate_EmptyTranslation_IsWarningOnly()
        {
            using (var ws = new TestWorkspace())
            {
                WriteAbout(ws);
                PutLangFile(ws, "Keyed/Empty.xml", "<LanguageData><Empty></Empty><Blank>   </Blank><Good>好的</Good></LanguageData>");
                var report = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(report.IsValid, string.Join("; ", report.Errors));
                Assert.Empty(report.Errors);
                Assert.Contains(report.Warnings, w => w.StartsWith("emptyTranslation:", StringComparison.Ordinal) && w.Contains("Empty"));
                Assert.Contains(report.Warnings, w => w.StartsWith("emptyTranslation:", StringComparison.Ordinal) && w.Contains("Blank"));
                Assert.Equal(3, report.KeyCount);
            }
        }

        [Fact]
        public void Validate_NoLanguageFiles_EmptyOrMissingDirectory_IsError()
        {
            using (var ws = new TestWorkspace())
            {
                WriteAbout(ws);

                // No Languages/<folder> at all.
                var missingDir = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(missingDir.IsValid);
                Assert.Contains(missingDir.Errors, e => e.StartsWith("missingLanguageDirectory:", StringComparison.Ordinal));
                Assert.Equal(0, missingDir.FileCount);

                // Directory exists but contains no XML language files.
                Directory.CreateDirectory(LangDir(ws));
                var emptyDir = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(emptyDir.IsValid);
                Assert.Contains(emptyDir.Errors, e => e.StartsWith("noLanguageFiles:", StringComparison.Ordinal));
                Assert.Equal(0, emptyDir.FileCount);
                Assert.Equal(0, emptyDir.KeyCount);

                // Non-XML files do not count as language files.
                PutLangFile(ws, "Keyed/readme.txt", "not xml");
                PutLangFile(ws, "Keyed/Keys.xml.bak", "<LanguageData><Greeting>x</Greeting></LanguageData>");
                var nonXml = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(nonXml.IsValid);
                Assert.Contains(nonXml.Errors, e => e.StartsWith("noLanguageFiles:", StringComparison.Ordinal));

                // ValidateLanguageDirectory behaves the same way for an empty directory.
                var langEmpty = RclePackValidator.ValidateLanguageDirectory(LangDir(ws));
                Assert.False(langEmpty.IsValid);
                Assert.Contains(langEmpty.Errors, e => e.StartsWith("noLanguageFiles:", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void Validate_DefInjectedFiles_MustBeUnderADefTypeDirectory()
        {
            using (var ws = new TestWorkspace())
            {
                WriteAbout(ws);
                PutLangFile(ws, "Keyed/Keys.xml", "<LanguageData><Greeting>你好</Greeting></LanguageData>");

                // DefInjected file directly at the root: no defType directory -> error.
                PutLangFile(ws, "DefInjected/Bad.xml", "<LanguageData><ThingDef.label>神经栈</ThingDef.label></LanguageData>");
                var atRoot = RclePackValidator.Validate(ws.PackRoot);
                Assert.False(atRoot.IsValid);
                Assert.Contains(atRoot.Errors, e => e.StartsWith("defInjectedMissingDefTypeDir:", StringComparison.Ordinal) && e.Contains("DefInjected/Bad.xml"));
                Assert.Equal(2, atRoot.FileCount);
                Assert.Equal(2, atRoot.KeyCount);
                File.Delete(Path.Combine(LangDir(ws), "DefInjected", "Bad.xml"));
                Directory.Delete(Path.Combine(LangDir(ws), "DefInjected"));

                // Proper DefInjected/<DefType>/<file>.xml layout is valid.
                PutLangFile(ws, "DefInjected/ThingDef/Good.xml", "<LanguageData><ThingDef.label>神经栈</ThingDef.label></LanguageData>");
                var good = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(good.IsValid, string.Join("; ", good.Errors));
                Assert.Equal(2, good.FileCount);
                Assert.Equal(2, good.KeyCount);

                // Deeper nesting is tolerated with a warning (still parsed and counted).
                PutLangFile(ws, "DefInjected/ThingDef/Nested/Deep.xml", "<LanguageData><ThingDef.description>描述</ThingDef.description></LanguageData>");
                var deep = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(deep.IsValid, string.Join("; ", deep.Errors));
                Assert.Contains(deep.Warnings, w => w.StartsWith("defInjectedDeepPath:", StringComparison.Ordinal));
                Assert.Equal(3, deep.KeyCount);
            }
        }

        [Fact]
        public void Validate_NullOrMissingRoot_DoesNotThrow_AndReportsErrors()
        {
            var nullReport = RclePackValidator.Validate(null);
            Assert.False(nullReport.IsValid);
            Assert.Contains(nullReport.Errors, e => e.StartsWith("invalidPackRoot:", StringComparison.Ordinal));
            Assert.NotNull(nullReport.Warnings);
            Assert.NotNull(nullReport.Errors);

            var emptyDirReport = RclePackValidator.ValidateLanguageDirectory(null);
            Assert.False(emptyDirReport.IsValid);
            Assert.Contains(emptyDirReport.Errors, e => e.StartsWith("invalidLanguageDirectory:", StringComparison.Ordinal));

            using (var ws = new TestWorkspace())
            {
                string missingRoot = Path.Combine(ws.Root, "does-not-exist");
                var report = RclePackValidator.Validate(missingRoot);
                Assert.False(report.IsValid);
                Assert.Contains(report.Errors, e => e.StartsWith("missingAbout:", StringComparison.Ordinal));
                Assert.Contains(report.Errors, e => e.StartsWith("missingLanguageDirectory:", StringComparison.Ordinal));
                Assert.Equal(0, report.FileCount);

                var missingLang = RclePackValidator.ValidateLanguageDirectory(Path.Combine(ws.Root, "no-such-langdir"));
                Assert.False(missingLang.IsValid);
                Assert.Contains(missingLang.Errors, e => e.StartsWith("missingLanguageDirectory:", StringComparison.Ordinal));

                // Invalid folder argument (path traversal) is rejected without touching anything.
                var badFolder = RclePackValidator.Validate(ws.PackRoot, "../..");
                Assert.False(badFolder.IsValid);
                Assert.Contains(badFolder.Errors, e => e.StartsWith("invalidTargetLanguageFolder:", StringComparison.Ordinal));
            }
        }
    }
}
