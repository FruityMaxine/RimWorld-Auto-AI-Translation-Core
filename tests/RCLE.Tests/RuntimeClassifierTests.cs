using System.Collections.Generic;
using System.Text.RegularExpressions;
using Rcle.Core.Runtime;
using Xunit;

namespace Rcle.Tests
{
    /// <summary>Tests for the runtime safety classifier and number templating (RcleRuntimeClassifier).</summary>
    public class RuntimeClassifierTests
    {
        [Theory]
        [InlineData("Neural Stack")]
        [InlineData("Order")]
        [InlineData("Research Complete")]
        [InlineData("Colonist {0} died.")]
        [InlineData("Warning: <color=red>low food</color>")]
        [InlineData("Health: 85%")]
        [InlineData("Pawn {0} died at 21:30")]
        [InlineData("Meet me at the gate")]
        [InlineData("Please return the book.")]
        [InlineData("First do this; then that.")]
        [InlineData("3 dogs")]
        [InlineData("The quick brown fox jumps over the lazy dog.")]
        [InlineData("OK")]
        [InlineData("Add 5 items to the stockpile.")]
        [InlineData("100% pure")]
        [InlineData("3 in the box")]
        [InlineData("Load 15 GB of data.")]
        [InlineData("A/B testing")]
        [InlineData("The temperature is 21°C in the room.")]
        [InlineData("Enable the mod; then restart.")]
        [InlineData("Warning: low food\nColonists are starving.")]
        [InlineData("Colonist: Hello there.\nColonist: How are you?")]
        [InlineData("Please return it to the stockpile.")]
        [InlineData("It costs $12.50.")]
        [InlineData("Raid incoming: 12 pirates.")]
        [InlineData("Auto-save complete.")]
        [InlineData("Research Complete: {0}")]
        [InlineData("<b>Hello</b> world")]
        [InlineData("[PAWN_nameDef] has arrived.")]
        [InlineData("[PAWN_nameDef] died at 21:30.")]
        public void Classify_KeepsOrdinaryUiText(string text)
        {
            RuntimeClassification c = RcleRuntimeClassifier.Classify(text);
            Assert.True(c.IsTranslatable, "expected translatable but filtered as '" + c.Reason + "': " + text);
            Assert.Equal("ok", c.Reason);
            Assert.False(string.IsNullOrEmpty(c.TemplatedText));
            Assert.NotNull(c.NumberSlots);
        }

        [Theory]
        [InlineData(null, "empty")]
        [InlineData("", "empty")]
        [InlineData("   \t\n ", "empty")]
        [InlineData("a", "tooShort")]
        [InlineData("85%", "noLetters")]
        [InlineData("123.4", "noLetters")]
        [InlineData("12 / 30", "noLetters")]
        [InlineData("...", "noLetters")]
        [InlineData("😀😀", "noLetters")]
        [InlineData("42", "noLetters")]
        [InlineData("[1, 2, 3]", "noLetters")]
        [InlineData("FPS: 60", "numericValue")]
        [InlineData("TPS: 240", "numericValue")]
        [InlineData("21°C", "numericValue")]
        [InlineData("18.5 kg", "numericValue")]
        [InlineData("100 km/h", "numericValue")]
        [InlineData("60 Hz", "numericValue")]
        [InlineData("200x150", "numericValue")]
        [InlineData("10:30 AM", "numericValue")]
        [InlineData("1,234.56 kg", "numericValue")]
        [InlineData("C:\\Users\\colonist\\AppData\\Local\\RimWorld", "filePath")]
        [InlineData("D:/SteamLibrary/steamapps/common/RimWorld", "filePath")]
        [InlineData("Config.xml", "filePath")]
        [InlineData("*.xml", "filePath")]
        [InlineData("steamapps/common/RimWorld", "filePath")]
        [InlineData("/Assets/Textures/Items/foo", "filePath")]
        [InlineData("Textures/Items/Weapons/foo", "filePath")]
        [InlineData("http://example.com/some/path", "url")]
        [InlineData("https://example.com/api?x=1", "url")]
        [InlineData("{\"key\": \"value\"}", "json")]
        [InlineData("[{\"id\":1,\"name\":\"x\"}]", "json")]
        [InlineData("neural_stack_id", "idStyle")]
        [InlineData("PAWN_nameDef", "idStyle")]
        [InlineData("NeuralStack", "idStyle")]
        [InlineData("neuralStack", "idStyle")]
        [InlineData("550e8400-e29b-41d4-a716-446655440000", "idStyle")]
        [InlineData("deadbeef1234", "idStyle")]
        [InlineData("author.mod.name", "idStyle")]
        [InlineData("name=Bob\nage=30", "keyValueConfig")]
        [InlineData("FPS: 60\nTPS: 240", "keyValueConfig")]
        [InlineData("a: 1\nb: 2\nc: 3", "keyValueConfig")]
        [InlineData("Health: 85%\nMood: 40%", "keyValueConfig")]
        [InlineData("NullReferenceException: Object reference not set to an instance of an object.", "codeSnippet")]
        [InlineData("   at Foo.Bar.Baz()", "codeSnippet")]
        [InlineData("   at Foo.Bar.Baz", "codeSnippet")]
        [InlineData("The stack trace:\n   at Foo.Bar()", "codeSnippet")]
        [InlineData("```csharp\nvar x = 1;\n```", "codeSnippet")]
        [InlineData("return value;", "codeSnippet")]
        [InlineData("return 0", "codeSnippet")]
        [InlineData("return 1 + 2", "codeSnippet")]
        [InlineData("return true", "codeSnippet")]
        [InlineData("var x = Calculate();", "codeSnippet")]
        [InlineData("x = 1;", "codeSnippet")]
        [InlineData("Console.WriteLine(\"hi\");", "codeSnippet")]
        [InlineData("return x + 1;", "codeSnippet")]
        [InlineData("Click => continue", "codeSnippet")]
        [InlineData("<color=red></color>", "markupOnly")]
        [InlineData("<b>  </b>", "markupOnly")]
        [InlineData("[PAWN_nameDef]", "tokensOnly")]
        [InlineData("{0} [PAWN_nameDef]", "tokensOnly")]
        [InlineData("{0}", "noLetters")]
        [InlineData("[角色名] {0}", "tokensOnly")]
        public void Classify_RejectsNonTranslatableText_WithReason(string text, string expectedReason)
        {
            RuntimeClassification c = RcleRuntimeClassifier.Classify(text);
            Assert.False(c.IsTranslatable, "expected filtered: " + text);
            Assert.Equal(expectedReason, c.Reason);
            Assert.Null(c.TemplatedText);
            Assert.NotNull(c.NumberSlots);
        }

        [Fact]
        public void Classify_TooLong_IsRejected_AndBoundaryIsAccepted()
        {
            string tooLong = new string('a', RcleRuntimeClassifier.MaxLength + 1);
            RuntimeClassification c = RcleRuntimeClassifier.Classify(tooLong);
            Assert.False(c.IsTranslatable);
            Assert.Equal("tooLong", c.Reason);

            string atLimit = new string('a', RcleRuntimeClassifier.MaxLength);
            Assert.True(RcleRuntimeClassifier.Classify(atLimit).IsTranslatable);

            // Whitespace is normalized before the length check: a long run of spaces does not make text "too long".
            string padded = "  Hello" + new string(' ', 4000) + "world  ";
            Assert.True(RcleRuntimeClassifier.Classify(padded).IsTranslatable);
        }

        [Fact]
        public void Classify_ExposesTemplateAndSlots_ForNumericText()
        {
            RuntimeClassification health = RcleRuntimeClassifier.Classify("Health: 85%");
            Assert.True(health.IsTranslatable);
            Assert.Equal("Health: {num0}%", health.TemplatedText);
            Assert.Equal(new[] { "85" }, health.NumberSlots);

            RuntimeClassification health2 = RcleRuntimeClassifier.Classify("Health: 40%");
            Assert.Equal(health.TemplatedText, health2.TemplatedText); // same cache key for dynamic numbers
            Assert.Equal(new[] { "40" }, health2.NumberSlots);

            RuntimeClassification ratio = RcleRuntimeClassifier.Classify("25 / 30");
            Assert.False(ratio.IsTranslatable); // pure numbers: no letters -> filtered before templating

            RuntimeClassification numbered = RcleRuntimeClassifier.Classify("Pawn {0} died at 21:30");
            Assert.True(numbered.IsTranslatable);
            Assert.Equal("Pawn {0} died at {num0}:{num1}", numbered.TemplatedText);
            Assert.Equal(new[] { "21", "30" }, numbered.NumberSlots);

            RuntimeClassification tokensOnlyTemplate = RcleRuntimeClassifier.Classify("Array [name1] and {num0} {0}");
            Assert.True(tokensOnlyTemplate.IsTranslatable);
            Assert.Equal("Array [name1] and {num0} {0}", tokensOnlyTemplate.TemplatedText);
            Assert.Empty(tokensOnlyTemplate.NumberSlots);
        }

        [Fact]
        public void TemplatedKey_NormalizesWhitespace_AndOnlyTemplatesBareNumericRuns()
        {
            int count;

            Assert.Equal("Health: {num0}%", RcleRuntimeClassifier.TemplatedKey("Health: 85%", out count));
            Assert.Equal(1, count);

            Assert.Equal("{num0} / {num1}", RcleRuntimeClassifier.TemplatedKey("25 / 30", out count));
            Assert.Equal(2, count);

            Assert.Equal("Pawn {0} died at {num0}:{num1}", RcleRuntimeClassifier.TemplatedKey("Pawn {0} died at 21:30", out count));
            Assert.Equal(2, count);

            Assert.Equal("Hello world", RcleRuntimeClassifier.TemplatedKey("  Hello   world  ", out count));
            Assert.Equal(0, count);

            Assert.Equal("Alpha Beta", RcleRuntimeClassifier.TemplatedKey("Alpha\n\nBeta", out count));
            Assert.Equal(0, count);

            Assert.Equal("Cost: {num0} credits ({num1}% off)", RcleRuntimeClassifier.TemplatedKey("Cost: 1,234.50 credits (20% off)", out count));
            Assert.Equal(2, count);
            Assert.Equal("Cost: {num0} credits ({num1}% off)", RcleRuntimeClassifier.TemplatedKey("Cost: 2,000.00 credits (50% off)", out count));
            Assert.Equal(2, count);

            Assert.Equal("HP {num0}/{num1}", RcleRuntimeClassifier.TemplatedKey("HP 100/100", out count));
            Assert.Equal(2, count);

            // Original brace/square tokens are copied verbatim; digits inside them are never replaced.
            Assert.Equal("Array [name1] and {num0} {0}", RcleRuntimeClassifier.TemplatedKey("Array [name1] and {num0} {0}", out count));
            Assert.Equal(0, count);

            Assert.Equal("[PAWN_age] is {num0}", RcleRuntimeClassifier.TemplatedKey("[PAWN_age] is 30", out count));
            Assert.Equal(1, count);

            Assert.Equal("", RcleRuntimeClassifier.TemplatedKey(null, out count));
            Assert.Equal(0, count);
            Assert.Equal("", RcleRuntimeClassifier.TemplatedKey("   ", out count));
            Assert.Equal(0, count);

            // 11+ slots keep two-digit indices unambiguous.
            string many = "1 2 3 4 5 6 7 8 9 10 11";
            string manyTemplate = RcleRuntimeClassifier.TemplatedKey(many, out count);
            Assert.Equal(11, count);
            Assert.Equal("{num0} {num1} {num2} {num3} {num4} {num5} {num6} {num7} {num8} {num9} {num10}", manyTemplate);
        }

        [Fact]
        public void RestoreNumbers_RoundTrips_AndLeavesUnknownPlaceholders()
        {
            Assert.Equal("健康：85%", RcleRuntimeClassifier.RestoreNumbers("健康：{num0}%", new List<string> { "85" }));
            Assert.Equal("健康：40%", RcleRuntimeClassifier.RestoreNumbers("健康：{num0}%", new List<string> { "40" }));

            Assert.Equal("殖民者 {0} 已死亡。", RcleRuntimeClassifier.RestoreNumbers("殖民者 {0} 已死亡。", new List<string>()));
            Assert.Equal("殖民者 {0} 于 21:30 死亡", RcleRuntimeClassifier.RestoreNumbers("殖民者 {0} 于 {num0}:{num1} 死亡", new List<string> { "21", "30" }));
            Assert.Equal("殖民者 {5} 于 08:05 死亡", RcleRuntimeClassifier.RestoreNumbers("殖民者 {5} 于 {num0}:{num1} 死亡", new List<string> { "08", "05" }));

            // Out-of-range slot indices are left as-is (never throw, never drop the text).
            Assert.Equal("x {num5} y 12", RcleRuntimeClassifier.RestoreNumbers("x {num5} y {num0}", new List<string> { "12" }));
            Assert.Equal("{num0}", RcleRuntimeClassifier.RestoreNumbers("{num0}", new List<string>()));
            Assert.Equal("{num0}", RcleRuntimeClassifier.RestoreNumbers("{num0}", null));
            Assert.Equal("", RcleRuntimeClassifier.RestoreNumbers(null, new List<string> { "1" }));
            Assert.Equal("no placeholders", RcleRuntimeClassifier.RestoreNumbers("no placeholders", new List<string> { "1" }));

            // Values are inserted literally: $ and backslashes must not be treated as replacement patterns.
            Assert.Equal("Price $1.50 (1\\2)", RcleRuntimeClassifier.RestoreNumbers("Price {num0} (1\\2)", new List<string> { "$1.50" }));
        }

        [Fact]
        public void TemplatedKey_AndRestoreNumbers_RoundTripForEveryTranslatableSample()
        {
            string[] samples =
            {
                "Health: 85%", "Colonist {0} died.", "Pawn {0} died at 21:30", "You have 12 of 30 items.",
                "Warning: <color=red>low food</color>", "Cost: 1,234.50 credits (20% off)", "Damage 3.5x for 10s",
                "Load 15 GB of data.", "[PAWN_age] is 30", "Order", "Colonist: Hello there.\nColonist: How are you?"
            };
            foreach (string sample in samples)
            {
                RuntimeClassification c = RcleRuntimeClassifier.Classify(sample);
                Assert.True(c.IsTranslatable, sample + " -> " + c.Reason);
                int count;
                string template = RcleRuntimeClassifier.TemplatedKey(sample, out count);
                Assert.Equal(c.TemplatedText, template);
                Assert.Equal(c.NumberSlots.Count, count);
                Assert.Equal(RcleRuntimeClassifier.NormalizeText(sample), RcleRuntimeClassifier.RestoreNumbers(template, c.NumberSlots));
            }
        }

        [Fact]
        public void Classify_NormalizesWhitespaceAndKeepsChineseText()
        {
            RuntimeClassification c = RcleRuntimeClassifier.Classify("  神经\r\n  栈  ");
            Assert.True(c.IsTranslatable, c.Reason);
            Assert.Equal("神经 栈", c.TemplatedText);

            // A placeholder-only string is still filtered even with Chinese-looking token names.
            Assert.False(RcleRuntimeClassifier.Classify("[角色名] {0}").IsTranslatable);
        }
    }
}
