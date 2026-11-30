using System.Linq;
using System.Text.Json;
using LoreGen.Diagnostics;
using LoreGen.Simulation;
using LoreGen.WorldGen;
using LoreGen.WorldGen.Generators;
using Xunit;

namespace LoreGen.Tests.Diagnostics
{
    /// <summary>The JSON list of several blocks that the map's "Copy as JSON" gives.</summary>
    public class BlockListTests
    {
        [Fact]
        public void ListsEachBlockInOrderWithItsStatus()
        {
            var engine = new SimEngine(14);
            engine.Configuration.GeneratorId = TectonicWorldGenerator.GeneratorId;
            engine.GenerateWorld();
            World world = engine.World;
            WorldBlock land = world.WorldBlock.ChildBlocksAsList().First(b => b.Status.Region != null);
            WorldBlock water = world.WorldBlock.ChildBlocksAsList().First(b => b.Status.WaterStatus == WorldBlockWaterStatus.Water);
            WorldBlock fine = world.WorldBlock.ChildBlocksAsList().First(b => b.ChildBlocks != null).ChildBlocks[0, 0];
            int detailed = world.WorldBlock.ChildBlocksAsList(true).Count(b => b.ChildBlocks != null);

            string text = BlockReport.WriteList(world, new[] { land, water, fine });

            using var doc = JsonDocument.Parse(text);
            var items = doc.RootElement.EnumerateArray().ToList();
            Assert.Equal(3, items.Count);
            Assert.Equal(GenerationLog.BlockPath(land), items[0].GetProperty("path").GetString());
            Assert.Equal(GenerationLog.BlockPath(water), items[1].GetProperty("path").GetString());
            Assert.Equal(GenerationLog.BlockPath(fine), items[2].GetProperty("path").GetString());
            Assert.Equal(2, items[2].GetProperty("depth").GetInt32());
            Assert.Equal(land.TrueWidth, items[0].GetProperty("trueWidth").GetInt32());

            // Entities carry their names, so the list stands on its own
            string region = items[0].GetProperty("status").GetProperty("Region").GetString();
            Assert.StartsWith(land.Status.Region.Name + " (Region#", region);
            Assert.Equal("Water", items[1].GetProperty("status").GetProperty("WaterStatus").GetString());
            Assert.False(items[1].GetProperty("status").TryGetProperty("Region", out _)); // nulls left out

            // Writing it makes no detail
            Assert.Equal(detailed, world.WorldBlock.ChildBlocksAsList(true).Count(b => b.ChildBlocks != null));
            Assert.Equal("[]", BlockReport.WriteList(world, new WorldBlock[0]));
        }
    }
}
