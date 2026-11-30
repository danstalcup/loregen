using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LoreGen.Diagnostics;
using LoreGen.Lang;
using LoreGen.Simulation;
using LoreGen.WorldGen;
using LoreGen.WorldGen.Generators;
using Xunit;

namespace LoreGen.Tests.Simulation
{
    /// <summary>
    /// World configs: a config saved from a world must generate that same world again, and a config this build cannot
    /// reproduce must say so rather than quietly making another world.
    /// </summary>
    public class WorldConfigTests
    {
        private static SimEngine Generate(int seed, string generator = TectonicWorldGenerator.GeneratorId, double? landFraction = null, LogLevel level = LogLevel.Off)
        {
            var engine = new SimEngine(seed);
            engine.Configuration.GeneratorId = generator;
            engine.Configuration.LanguageStyle = LanguageStyle.Phonetic;
            engine.Configuration.LogLevel = level;
            if (landFraction.HasValue) engine.Configuration.GeneratorSettings["LandFraction"] = landFraction.Value;
            engine.GenerateWorld();
            return engine;
        }

        private static string Fingerprint(World world)
        {
            var sb = new StringBuilder(GeneratorContractTests.Describe(world));
            foreach (WorldBlock b in world.WorldBlock.ChildBlocksAsList(true))
                sb.Append(b.Status.Elevation?.ToString("R", CultureInfo.InvariantCulture)).Append('/')
                  .Append(b.Status.Moisture?.ToString("R", CultureInfo.InvariantCulture)).Append(';');
            return sb.ToString();
        }

        private static WorldConfig SavedConfig(int seed = 5, double landFraction = 0.37)
        {
            return WorldConfig.Parse(WorldConfig.FromWorld(Generate(seed, landFraction: landFraction).World).ToJson());
        }

        [Fact]
        public void ConfigRecordsWhatMadeTheWorld()
        {
            World world = Generate(5, landFraction: 0.37).World;
            WorldConfig config = WorldConfig.FromWorld(world);

            Assert.Equal(5, config.Seed);
            Assert.Equal(TectonicWorldGenerator.GeneratorId, config.GeneratorId);
            Assert.Equal(new TectonicWorldGenerator().Version, config.GeneratorVersion);
            Assert.Equal(LanguageStyle.Phonetic, config.LanguageStyle);
            Assert.Equal(0.37, config.Settings["LandFraction"]);
            Assert.Contains("WorldRules.csv", config.DataFiles.Keys);
            Assert.Contains("TectonicGeneratorRules.csv", config.DataFiles.Keys);
        }

        [Fact]
        public void ConfigSurvivesSavingAndLoading()
        {
            World world = Generate(5, landFraction: 0.1 + 0.2).World; // a value with no short decimal form
            WorldConfig saved = WorldConfig.FromWorld(world);
            saved.Note = "the river near the north coast runs uphill";
            saved.LogLevel = LogLevel.Trace;
            saved.LogFocus = new LogFocus(10, 20, 30, 40);
            saved.TracedBlock = "3,4/5,6";

            WorldConfig loaded = WorldConfig.Parse(saved.ToJson());

            Assert.Equal(saved.Seed, loaded.Seed);
            Assert.Equal(saved.GeneratorId, loaded.GeneratorId);
            Assert.Equal(saved.GeneratorVersion, loaded.GeneratorVersion);
            Assert.Equal(saved.LanguageStyle, loaded.LanguageStyle);
            Assert.Equal(0.1 + 0.2, loaded.Settings["LandFraction"]); // exactly
            Assert.Equal(saved.DataFiles, loaded.DataFiles);
            Assert.Equal(saved.Note, loaded.Note);
            Assert.Equal(LogLevel.Trace, loaded.LogLevel);
            Assert.Equal((10, 20, 30, 40), (loaded.LogFocus.X, loaded.LogFocus.Y, loaded.LogFocus.Width, loaded.LogFocus.Height));
            Assert.Equal("3,4/5,6", loaded.TracedBlock);
        }

        [Theory]
        [InlineData(TectonicWorldGenerator.GeneratorId)]
        [InlineData(NoiseWorldGenerator.GeneratorId)]
        [InlineData(LegacyWorldGenerator.GeneratorId)]
        public void ConfigGeneratesTheSameWorldAgain(string generator)
        {
            SimEngine original = Generate(77, generator, generator == LegacyWorldGenerator.GeneratorId ? (double?)null : 0.42);
            string json = WorldConfig.FromWorld(original.World).ToJson();

            SimEngine again = SimEngine.FromConfig(WorldConfig.Parse(json));
            again.GenerateWorld();

            Assert.Equal(Fingerprint(original.World), Fingerprint(again.World));
            Assert.Equal(original.World.Name, again.World.Name);
        }

        [Fact]
        public void ASavedConfigIsReproducibleInTheSameBuild()
        {
            WorldConfigCheck check = SavedConfig().Check(new SimEngine(1));
            Assert.True(check.CanGenerate, check.ToString());
            Assert.True(check.Reproducible, check.ToString());
            Assert.Empty(check.Problems);
            Assert.Empty(check.Differences);
        }

        [Fact]
        public void AnotherGeneratorVersionIsADifferenceAndIsRefusedUnlessAllowed()
        {
            WorldConfig config = SavedConfig();
            config.GeneratorVersion = "1";

            WorldConfigCheck check = config.Check(new SimEngine(1));
            Assert.True(check.CanGenerate);
            Assert.False(check.Reproducible);
            Assert.Contains(check.Differences, d => d.Contains("version 1"));
            Assert.Equal(new TectonicWorldGenerator().Version, check.GeneratorVersionHere);

            var refused = Assert.Throws<WorldConfigException>(() => SimEngine.FromConfig(config));
            Assert.NotNull(refused.Check);

            SimEngine anyway = SimEngine.FromConfig(config, allowDifferences: true);
            anyway.GenerateWorld();
            Assert.Equal(0.37, anyway.World.GeneratorSettings["LandFraction"]);
        }

        [Fact]
        public void TheEngineRefusesToGenerateWithAnotherGeneratorVersion()
        {
            var engine = new SimEngine(3);
            engine.Configuration.GeneratorId = TectonicWorldGenerator.GeneratorId;
            engine.Configuration.RequiredGeneratorVersion = "not-this-one";
            Assert.Throws<WorldConfigException>(() => engine.GenerateWorld());
            Assert.Throws<WorldConfigException>(() => engine.BeginWorldGeneration());
            Assert.Null(engine.World);

            engine.Configuration.RequiredGeneratorVersion = new TectonicWorldGenerator().Version;
            engine.GenerateWorld();
            Assert.NotNull(engine.World);
        }

        [Fact]
        public void AnUnknownGeneratorCannotBeGenerated()
        {
            WorldConfig config = SavedConfig();
            config.GeneratorId = "no-such-generator";
            WorldConfigCheck check = config.Check(new SimEngine(1));
            Assert.False(check.CanGenerate);
            Assert.Contains(check.Problems, p => p.Contains("no-such-generator") && p.Contains(TectonicWorldGenerator.GeneratorId));
            Assert.Throws<WorldConfigException>(() => SimEngine.FromConfig(config, allowDifferences: true));
        }

        [Fact]
        public void UnknownOrOutOfRangeSettingsCannotBeGenerated()
        {
            WorldConfig config = SavedConfig();
            config.Settings["Wobble"] = 1;
            config.Settings["Plates"] = 500;
            WorldConfigCheck check = config.Check(new SimEngine(1));
            Assert.False(check.CanGenerate);
            Assert.Contains(check.Problems, p => p.Contains("'Wobble'"));
            Assert.Contains(check.Problems, p => p.Contains("'Plates'") && p.Contains("range"));
        }

        [Fact]
        public void ChangedOrMissingDataFilesAreDifferences()
        {
            WorldConfig config = SavedConfig();
            config.DataFiles["TerrainRules.csv"] = "0000000000000000";
            config.DataFiles["NotShipped.csv"] = "0000000000000000";
            config.DataFiles["../../secret.txt"] = "0000000000000000";
            WorldConfigCheck check = config.Check(new SimEngine(1));
            Assert.True(check.CanGenerate);
            Assert.False(check.Reproducible);
            Assert.Equal(new[] { "TerrainRules.csv" }, check.DifferentDataFiles);
            Assert.Contains(check.Differences, d => d.Contains("NotShipped.csv"));
            Assert.Contains(check.Differences, d => d.Contains("secret.txt"));
        }

        [Fact]
        public void DataFileHashesIgnoreLineEndings()
        {
            var engine = new SimEngine(1);
            string folder = Path.Combine(Path.GetTempPath(), "loregen-config-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string embedded = engine.SimData.HashDataFile("WorldRules.csv");
                string[] lines = engine.SimData.LoadLines("WorldRules.csv");
                File.WriteAllText(Path.Combine(folder, "WorldRules.csv"), string.Join("\r\n", lines) + "\r\n");
                engine.SimData.DataFolder = folder;
                Assert.Equal(embedded, engine.SimData.HashDataFile("WorldRules.csv"));

                File.WriteAllText(Path.Combine(folder, "WorldRules.csv"), string.Join("\n", lines) + "\nExtra,1\n");
                Assert.NotEqual(embedded, engine.SimData.HashDataFile("WorldRules.csv"));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void ANewerFormatCannotBeGenerated()
        {
            string json = "{ \"type\": \"loregen-world-config\", \"format\": 99, \"loregen\": \"9.0\", \"seed\": 1, \"generator\": { \"id\": \"tectonic\", \"version\": \"11\" }, \"somethingNew\": [1, 2] }";
            WorldConfig config = WorldConfig.Parse(json);
            WorldConfigCheck check = config.Check(new SimEngine(1));
            Assert.False(check.CanGenerate);
            Assert.Contains(check.Problems, p => p.Contains("newer"));
        }

        [Fact]
        public void AHandWrittenConfigNeedsOnlyASeedAndGenerator()
        {
            WorldConfig config = WorldConfig.Parse("{ \"type\": \"loregen-world-config\", \"seed\": 12, \"generator\": \"noise\", // a comment\n }");
            Assert.Equal(12, config.Seed);
            Assert.Equal("noise", config.GeneratorId);
            Assert.Null(config.GeneratorVersion);

            WorldConfigCheck check = config.Check(new SimEngine(1));
            Assert.True(check.Reproducible);
            Assert.NotEmpty(check.Notes); // says which version will be used

            SimEngine engine = SimEngine.FromConfig(config);
            engine.GenerateWorld();
            Assert.Equal(NoiseWorldGenerator.GeneratorId, engine.World.GeneratorId);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json at all")]
        [InlineData("[1, 2, 3]")]
        [InlineData("{ \"type\": \"something-else\" }")]
        [InlineData("{ \"type\": \"loregen-world-config\", \"generator\": \"noise\" }")]
        [InlineData("{ \"type\": \"loregen-world-config\", \"seed\": 1.5, \"generator\": \"noise\" }")]
        [InlineData("{ \"type\": \"loregen-world-config\", \"seed\": 1 }")]
        [InlineData("{ \"type\": \"loregen-world-config\", \"seed\": 1, \"generator\": \"noise\", \"languageStyle\": \"Klingon\" }")]
        [InlineData("{ \"type\": \"loregen-world-config\", \"seed\": 1, \"generator\": \"noise\", \"settings\": { \"LandFraction\": \"lots\" } }")]
        public void MalformedConfigsAreRejectedWithAReason(string text)
        {
            var ex = Assert.Throws<WorldConfigException>(() => WorldConfig.Parse(text));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        }

        [Fact]
        public void AGenerationLogCarriesItsWorldsConfig()
        {
            SimEngine engine = Generate(9, landFraction: 0.33, level: LogLevel.Summary);
            engine.World.Log.TracedBlock = "1,2";
            string log = engine.World.Log.ToJsonLines(engine.World);

            WorldConfig fromText = WorldConfig.Parse(log);
            WorldConfig fromReader = WorldConfig.Parse(new StringReader(log));

            foreach (WorldConfig config in new[] { fromText, fromReader })
            {
                Assert.Equal(9, config.Seed);
                Assert.Equal(0.33, config.Settings["LandFraction"]);
                Assert.Equal(LogLevel.Summary, config.LogLevel);
                Assert.Equal("1,2", config.TracedBlock);
                Assert.True(config.Check(engine).Reproducible);
            }

            SimEngine again = SimEngine.FromConfig(fromText);
            again.GenerateWorld();
            Assert.Equal(Fingerprint(engine.World), Fingerprint(again.World));
            Assert.NotNull(again.World.Log); // the log level came with the config
        }

        [Fact]
        public void ABlockReportCarriesItsWorldsConfig()
        {
            SimEngine engine = Generate(9);
            string report = BlockReport.Write(engine.World, engine.World.WorldBlock.ChildBlocks[2, 2]);
            WorldConfig config = WorldConfig.Parse(report);
            Assert.Equal(9, config.Seed);
            Assert.Equal(TectonicWorldGenerator.GeneratorId, config.GeneratorId);
        }

        [Fact]
        public void AJsonConfigFileCanBeGivenToTheEngine()
        {
            SimEngine original = Generate(21, landFraction: 0.4);
            string path = Path.Combine(Path.GetTempPath(), "loregen-world-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                WorldConfig.FromWorld(original.World).Save(path);
                var engine = new SimEngine(path);
                Assert.True(engine.Configuration.ConfigFileSuccessfullyRead);
                Assert.Equal(new TectonicWorldGenerator().Version, engine.Configuration.RequiredGeneratorVersion);
                engine.GenerateWorld();
                Assert.Equal(Fingerprint(original.World), Fingerprint(engine.World));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
