using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using LoreGen.Diagnostics;
using LoreGen.Simulation;
using LoreGen.WorldGen;
using LoreGen.WorldGen.Generators;
using Xunit;

namespace LoreGen.Tests.Diagnostics
{
    /// <summary>
    /// The generation log: it must never change the world, must be valid JSON Lines, and must tell the truth about how
    /// recorded blocks came to be.
    /// </summary>
    public class GenerationLogTests
    {
        private static SimEngine Generate(int seed, string generator = TectonicWorldGenerator.GeneratorId, LogLevel level = LogLevel.Off, LogFocus focus = null)
        {
            var engine = new SimEngine(seed);
            engine.Configuration.GeneratorId = generator;
            engine.Configuration.LogLevel = level;
            engine.Configuration.LogFocus = focus;
            engine.GenerateWorld();
            return engine;
        }

        // A land block near the middle of the largest continent, to focus on
        private static WorldBlock SomeLandBlock(World world)
        {
            var continent = world.Continents.OrderByDescending(c => c.ContinentArea.Area()).First();
            var blocks = continent.ContinentArea.Blocks().ToList();
            return blocks[blocks.Count / 2];
        }

        // A coastal top-level block that has sub-blocks, where most odd shapes turn up
        private static WorldBlock SomeDetailedCoast(World world)
        {
            return world.WorldBlock.ChildBlocksAsList()
                .Where(b => b.ChildBlocks != null && b.Status.WaterStatus == WorldBlockWaterStatus.Coastline)
                .OrderBy(b => b.Y).ThenBy(b => b.X).First();
        }

        /// <summary>Everything about a world, including the numbers the generic contract description leaves out.</summary>
        private static string Fingerprint(World world)
        {
            var sb = new StringBuilder(GeneratorContractTests.Describe(world));
            foreach (WorldBlock b in world.WorldBlock.ChildBlocksAsList(true))
            {
                WorldBlockStatus s = b.Status;
                sb.Append(s.Elevation?.ToString("R", CultureInfo.InvariantCulture)).Append('/')
                  .Append(s.Temperature?.ToString("R", CultureInfo.InvariantCulture)).Append('/')
                  .Append(s.Moisture?.ToString("R", CultureInfo.InvariantCulture)).Append('/')
                  .Append(s.Hydration?.ToString("R", CultureInfo.InvariantCulture)).Append('/')
                  .Append(s.Subregion?.Name).Append('/').Append(s.Lake?.Name).Append(';');
            }
            return sb.ToString();
        }

        // ---- Logging never changes the world ----------------------------------------------------

        [Theory]
        [InlineData(TectonicWorldGenerator.GeneratorId)]
        [InlineData(NoiseWorldGenerator.GeneratorId)]
        public void LoggingDoesNotChangeTheWorld(string generator)
        {
            var plain = Generate(31, generator);
            var focus = LogFocus.Around(SomeDetailedCoast(plain.World));
            var decisions = Generate(31, generator, LogLevel.Decisions);
            var trace = Generate(31, generator, LogLevel.Trace, focus);

            string expected = Fingerprint(plain.World);
            Assert.Equal(expected, Fingerprint(decisions.World));
            Assert.Equal(expected, Fingerprint(trace.World));
            Assert.NotEmpty(trace.World.Log.Events);

            // Detail made later, when zooming in, is the same too
            foreach (var engine in new[] { plain, decisions, trace })
            {
                WorldBlock coast = SomeDetailedCoast(engine.World);
                foreach (WorldBlock child in coast.ChildBlocks) engine.World.EnsureChildren(child);
            }
            expected = Fingerprint(plain.World);
            Assert.Equal(expected, Fingerprint(decisions.World));
            Assert.Equal(expected, Fingerprint(trace.World));
        }

        [Fact]
        public void WithLoggingOffThereIsNoLog()
        {
            var engine = Generate(5);
            Assert.Null(engine.Log);
            Assert.Null(engine.World.Log);
        }

        // ---- The written log ----------------------------------------------------------------------

        [Fact]
        public void TheLogIsValidJsonLinesWithAHeaderAndSummary()
        {
            var engine = Generate(12, level: LogLevel.Decisions);
            string text = engine.World.Log.ToJsonLines(engine.World);
            string[] lines = text.TrimEnd('\n').Split('\n');
            Assert.True(lines.Length > 3);

            using (var header = JsonDocument.Parse(lines[0]))
            {
                Assert.Equal("header", header.RootElement.GetProperty("type").GetString());
                Assert.Equal(12, header.RootElement.GetProperty("seed").GetInt32());
                Assert.Equal(TectonicWorldGenerator.GeneratorId, header.RootElement.GetProperty("generator").GetString());
                Assert.Equal("Decisions", header.RootElement.GetProperty("level").GetString());
            }
            using (var summary = JsonDocument.Parse(lines[lines.Length - 1]))
            {
                Assert.Equal("summary", summary.RootElement.GetProperty("type").GetString());
                var entities = summary.RootElement.GetProperty("entities").EnumerateArray().ToList();
                Assert.Contains(entities, e => e.GetProperty("id").GetString().StartsWith("Region#"));
                Assert.All(entities, e => Assert.False(string.IsNullOrEmpty(e.GetProperty("id").GetString())));
            }
            int last = 0;
            foreach (string line in lines.Skip(1).Take(lines.Length - 2))
            {
                using var e = JsonDocument.Parse(line);
                int seq = e.RootElement.GetProperty("seq").GetInt32();
                Assert.Equal(last + 1, seq);
                last = seq;
                Assert.False(string.IsNullOrEmpty(e.RootElement.GetProperty("kind").GetString()));
            }
        }

        [Fact]
        public void EveryStepIsRecorded()
        {
            var engine = new SimEngine(8);
            engine.Configuration.GeneratorId = TectonicWorldGenerator.GeneratorId;
            engine.Configuration.LogLevel = LogLevel.Summary;
            var generation = engine.BeginWorldGeneration();
            generation.RunToEnd();
            var begun = engine.World.Log.Events.Where(e => e.Kind == "step" && e.Topic == "begin").Select(e => e.Step).ToList();
            Assert.Equal(generation.StepNames.Concat(new[] { "Finishing" }), begun);
            Assert.DoesNotContain(engine.World.Log.Events, e => e.Kind == "set" || e.Kind == "decision");
        }

        [Fact]
        public void WorldWideDecisionsAreRecorded()
        {
            var log = Generate(14, level: LogLevel.Decisions).World.Log;
            Assert.Single(log.Events, e => e.Topic == "sea-level");
            Assert.Contains(log.Events, e => e.Topic == "biome" && e.Data["candidates"] != null && e.Data["region"] != null);
            Assert.Contains(log.Events, e => e.Kind == "create" && e.Topic == "continent");
            Assert.Contains(log.Events, e => e.Kind == "create" && e.Topic == "feature");
        }

        // ---- Block histories tell the truth -------------------------------------------------------

        [Fact]
        public void ReplayingSetEventsGivesEachRecordedBlocksStatus()
        {
            var world = Generate(21, level: LogLevel.Decisions).World;
            var last = new Dictionary<(WorldBlock, string), object>();
            foreach (LogEvent e in world.Log.Events.Where(e => e.Kind == "set")) last[(e.Block, e.Topic)] = e.Data["to"];
            Assert.NotEmpty(last);

            foreach (var entry in last)
            {
                WorldBlockStatus s = entry.Key.Item1.Status;
                object now = entry.Key.Item2 switch
                {
                    "Continent" => s.Continent, "Ocean" => s.Ocean, "Sea" => s.Sea, "Region" => s.Region, "Subregion" => s.Subregion,
                    "Terrain" => s.Terrain, "Hydration" => s.Hydration, "Elevation" => s.Elevation, "Temperature" => s.Temperature,
                    "Moisture" => s.Moisture, "WaterStatus" => s.WaterStatus, "Plate" => s.Plate, "Lake" => s.Lake,
                    _ => throw new InvalidOperationException(entry.Key.Item2)
                };
                Assert.Equal(now, entry.Value);
            }
        }

        [Fact]
        public void EveryTopLevelLandBlockHasATerrainDecision()
        {
            var world = Generate(22, level: LogLevel.Decisions).World;
            var decided = world.Log.Events.Where(e => e.Topic == "terrain" && e.Block != null && e.Block.Depth == 1).ToList();
            var land = world.WorldBlock.ChildBlocksAsList().Where(b => b.Status.WaterStatus != WorldBlockWaterStatus.Water).ToList();
            Assert.Equal(land.Count, decided.Select(e => e.Block).Distinct().Count());
            Assert.All(decided, e =>
            {
                Assert.NotNull(e.Data["inputs"]);
                Assert.NotNull(e.Data["candidates"]);
                Assert.NotNull(e.Data["chosen"]);
            });
        }

        [Fact]
        public void TraceRecordsOnlyBlocksInTheFocus()
        {
            var plain = Generate(33);
            var focus = LogFocus.Around(SomeDetailedCoast(plain.World), 0);
            var log = Generate(33, level: LogLevel.Trace, focus: focus).World.Log;

            var blockEvents = log.Events.Where(e => e.Block != null).ToList();
            Assert.Contains(blockEvents, e => e.Block.Depth == 2 && e.Kind == "set");
            Assert.Contains(blockEvents, e => e.Topic == "fine-cell");
            Assert.All(blockEvents, e => Assert.True(focus.Overlaps(e.Block), GenerationLog.BlockPath(e.Block) + " is outside the focus"));
        }

        [Fact]
        public void DetailMadeWhenZoomingInIsLogged()
        {
            var plain = Generate(41);
            WorldBlock target = SomeDetailedCoast(plain.World).ChildBlocks.Cast<WorldBlock>().First(b => b.Status.WaterStatus != WorldBlockWaterStatus.Water);
            string path = GenerationLog.BlockPath(target);

            var engine = Generate(41, level: LogLevel.Trace, focus: LogFocus.Around(target));
            int before = engine.World.Log.Events.Count;
            WorldBlock again = GenerationLog.FindBlock(engine.World, path);
            Assert.Equal(target.TrueX, again.TrueX);
            Assert.True(engine.World.EnsureChildren(again));

            var zoom = engine.World.Log.Events.Skip(before).ToList();
            Assert.All(zoom, e => Assert.Equal(GenerationLog.ZoomStep, e.Step));
            Assert.Contains(zoom, e => e.Kind == "create" && e.Topic == "block" && e.Data["status"] != null);
            Assert.Contains(zoom, e => e.Topic == "terrain" && e.Block.Depth == 3);
            Assert.All(zoom.Where(e => e.Block != null), e => Assert.StartsWith("Detail of", e.Phase));
        }

        [Fact]
        public void BlockPathsFindTheirBlocks()
        {
            var world = Generate(3).World;
            WorldBlock coast = SomeDetailedCoast(world);
            WorldBlock child = coast.ChildBlocks[3, 4];
            Assert.Same(coast, GenerationLog.FindBlock(world, GenerationLog.BlockPath(coast)));
            Assert.Same(child, GenerationLog.FindBlock(world, GenerationLog.BlockPath(child)));
            Assert.Equal(GenerationLog.BlockPath(coast) + "/3,4", GenerationLog.BlockPath(child));
            Assert.Null(GenerationLog.FindBlock(world, "999,999"));
            Assert.Null(GenerationLog.FindBlock(world, "nonsense"));
        }

        [Fact]
        public void EventsBeyondTheLimitAreCountedNotKept()
        {
            var engine = new SimEngine(4);
            engine.Configuration.GeneratorId = TectonicWorldGenerator.GeneratorId;
            engine.Configuration.LogLevel = LogLevel.Decisions;
            var generation = engine.BeginWorldGeneration();
            generation.Log.MaxEvents = 50;
            generation.RunToEnd();
            Assert.Equal(50, engine.World.Log.Events.Count);
            Assert.True(engine.World.Log.DroppedCount > 0);
            string summary = engine.World.Log.ToJsonLines(engine.World).TrimEnd('\n').Split('\n').Last();
            using var doc = JsonDocument.Parse(summary);
            Assert.NotEmpty(doc.RootElement.GetProperty("droppedByKind").EnumerateObject());
        }

        // ---- Block reports ------------------------------------------------------------------------

        [Fact]
        public void ABlockReportExplainsATracedBlockWithoutMakingDetail()
        {
            var plain = Generate(52);
            WorldBlock coast = SomeDetailedCoast(plain.World);
            WorldBlock target = coast.ChildBlocks.Cast<WorldBlock>().First(b => b.Status.WaterStatus != WorldBlockWaterStatus.Water);
            var engine = Generate(52, level: LogLevel.Trace, focus: LogFocus.Around(target));
            WorldBlock block = GenerationLog.FindBlock(engine.World, GenerationLog.BlockPath(target));

            int blocksBefore = engine.World.WorldBlock.ChildBlocksAsList(true).Count;
            string report = BlockReport.Write(engine.World, block);
            Assert.Equal(blocksBefore, engine.World.WorldBlock.ChildBlocksAsList(true).Count);

            using var doc = JsonDocument.Parse(report);
            JsonElement root = doc.RootElement;
            Assert.Equal(GenerationLog.BlockPath(block), root.GetProperty("block").GetProperty("path").GetString());
            Assert.Equal(52, root.GetProperty("world").GetProperty("seed").GetInt32());
            Assert.True(root.GetProperty("log").GetProperty("blockRecorded").GetBoolean());
            Assert.NotEmpty(root.GetProperty("history").EnumerateArray());
            Assert.Contains(root.GetProperty("history").EnumerateArray(), e => e.GetProperty("topic").GetString() == "fine-cell");
            Assert.Single(root.GetProperty("ancestors").EnumerateArray());
            Assert.Equal(8, root.GetProperty("neighbours").GetArrayLength());
            Assert.Equal(JsonValueKind.Object, root.GetProperty("terrainNow").ValueKind);
            Assert.NotEmpty(root.GetProperty("entities").EnumerateArray());
        }

        [Fact]
        public void ABlockReportWorksWithoutALog()
        {
            var world = Generate(53).World;
            using var doc = JsonDocument.Parse(BlockReport.Write(world, SomeLandBlock(world)));
            Assert.Equal("Off", doc.RootElement.GetProperty("log").GetProperty("level").GetString());
            Assert.Empty(doc.RootElement.GetProperty("history").EnumerateArray());
        }
    }
}
