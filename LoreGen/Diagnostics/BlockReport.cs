using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

using LoreGen.Features;
using LoreGen.WorldGen;
using LoreGen.WorldGen.Generators;

namespace LoreGen.Diagnostics
{
    /// <summary>
    /// Everything known about why one block is the way it is, as one JSON document: which world it is in, where it is,
    /// its status now, its ancestors and neighbours, the features over it, how its terrain scores against the terrain
    /// rules, and every event in the world's <see cref="GenerationLog"/> about it, its ancestors and the entities it
    /// belongs to. Made to be handed, with the source code, to someone (or an AI) asked to explain an odd-looking block.
    ///
    /// Making a report never makes detail that does not exist yet, draws random numbers or changes the world.
    /// </summary>
    public static class BlockReport
    {
        /// <summary>Text at the top of every report explaining how to read it.</summary>
        public const string Readme =
            "LoreGen block report. 'world' identifies the world (the same seed, generator, version and settings always give the same " +
            "world; 'config' holds them as a LoreGen world config, which can be imported to generate the same world again). 'block' is the block asked about: its path ('12,7/3,4' is child 3,4 of top-level block 12,7; top-level blocks " +
            "are 1000 km, and each level is ten times finer, down to 100 m at depth 5), depth and rectangle in 100 m units. " +
            "'status' is what the block is now. 'ancestors' are the blocks containing it, coarsest first, whose status it started " +
            "from. 'neighbours' are the blocks around it at the same depth that exist. 'children' summarises its sub-blocks, if " +
            "it has any. 'features' are the geographic features covering it. 'terrainNow' re-scores the block's current inputs " +
            "against the terrain rules (the same calculation the generator used; if an input changed after the terrain was " +
            "chosen it can differ from the original choice). 'log' says what the generation log recorded for this block; 'history' " +
            "lists the log's events about this block and its ancestors in order (kinds: set = a status field changed, decision = " +
            "a choice with its inputs and alternatives, create, note, warn), and 'related' lists world-level events that mention " +
            "the entities the block belongs to. Entities are named Type#n; 'entities' gives their names and sizes.";

        /// <summary>
        /// Writes the report on a block as indented JSON.
        /// </summary>
        /// <param name="world">The world the block is in</param>
        /// <param name="block">The block</param>
        /// <param name="maxHistory">The most history events to include (the latest are kept)</param>
        public static string Write(World world, WorldBlock block, int maxHistory = 2000)
        {
            if (world == null) throw new ArgumentNullException("world");
            if (block == null) throw new ArgumentNullException("block");
            EntityNames names = new EntityNames();
            names.RegisterWorld(world);
            HashSet<object> mentioned = new HashSet<object>(ReferenceEqualityComparer.Instance);

            using (MemoryStream stream = new MemoryStream())
            {
                using (Utf8JsonWriter json = new Utf8JsonWriter(stream, new JsonWriterOptions
                {
                    Indented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                }))
                {
                    json.WriteStartObject();
                    json.WriteString("type", "block-report");
                    json.WriteNumber("format", GenerationLog.FormatVersion);
                    json.WriteString("readme", Readme);

                    WriteWorld(json, world);
                    json.WritePropertyName("config");
                    Simulation.WorldConfig.FromWorld(world).WriteTo(json);
                    WriteBlock(json, block);

                    json.WritePropertyName("status");
                    Value(json, GenerationLog.StatusSnapshot(block.Status), names, mentioned);

                    json.WriteStartArray("ancestors");
                    List<WorldBlock> chain = new List<WorldBlock>();
                    for (WorldBlock b = block.ParentBlock; b != null && b.ParentBlock != null; b = b.ParentBlock) chain.Add(b);
                    chain.Reverse();
                    foreach (WorldBlock b in chain)
                    {
                        json.WriteStartObject();
                        json.WriteString("path", GenerationLog.BlockPath(b));
                        json.WriteString("scale", b.ScaleName);
                        json.WritePropertyName("status");
                        Value(json, GenerationLog.StatusSnapshot(b.Status), names, mentioned);
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();

                    WriteNeighbours(json, world, block, names, mentioned);
                    WriteChildren(json, block, names, mentioned);

                    json.WriteStartArray("features");
                    foreach (GeographicFeature feature in world.FeaturesAt(block))
                    {
                        mentioned.Add(feature);
                        json.WriteStartObject();
                        json.WriteString("feature", names.Of(feature));
                        json.WriteString("name", feature.Name);
                        json.WriteString("featureType", feature.Type.Id);
                        json.WriteString("scope", feature.Scope.ToString());
                        if (feature.Depth == block.Depth)
                        {
                            json.WriteBoolean("member", feature.Footprint.IsMember(block));
                            json.WriteBoolean("edge", feature.Footprint.IsEdge(block));
                        }
                        else json.WriteString("coverage", feature.Depth > block.Depth ? "the feature is finer than this block and lies partly inside it" : "the feature is coarser; this block lies inside one of its blocks");
                        if (feature.Parent != null) json.WriteString("parent", names.Of(feature.Parent));
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();

                    WriteTerrain(json, world, block, names, mentioned);
                    WriteHistory(json, world, block, names, mentioned, maxHistory);

                    json.WriteStartArray("entities");
                    foreach (KeyValuePair<object, string> entity in names.All)
                    {
                        if (!mentioned.Contains(entity.Key)) continue;
                        json.WriteStartObject();
                        json.WriteString("id", entity.Value);
                        GenerationLog.DescribeEntity(json, entity.Key, names);
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                    json.WriteEndObject();
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static void WriteWorld(Utf8JsonWriter json, World world)
        {
            json.WriteStartObject("world");
            json.WriteNumber("seed", world.SimEngine.Rnd.Seed);
            json.WriteString("generator", world.GeneratorId);
            json.WriteString("generatorVersion", world.GeneratorVersion);
            json.WriteString("languageStyle", world.LanguageStyle.ToString());
            json.WriteStartObject("settings");
            if (world.GeneratorSettings != null)
                foreach (KeyValuePair<string, double> s in world.GeneratorSettings.OrderBy(s => s.Key, StringComparer.Ordinal))
                {
                    json.WritePropertyName(s.Key);
                    GenerationLog.WriteValue(json, s.Value, null, 0);
                }
            json.WriteEndObject();
            json.WriteNumber("columns", world.WorldBlock.Width);
            json.WriteNumber("rows", world.WorldBlock.Height);
            json.WriteEndObject();
        }

        /// <summary>
        /// A short description of each of several blocks, as an indented JSON array (one object per block, in the order
        /// given): its path, depth, scale and rectangle, whether it has sub-blocks, its status, and the features over it.
        /// Entities are written as "Name (Type#n)", so the list stands on its own. Lighter than a full report per block;
        /// for comparing a handful of blocks side by side. Makes no detail and changes nothing.
        /// </summary>
        public static string WriteList(World world, IEnumerable<WorldBlock> blocks)
        {
            if (world == null) throw new ArgumentNullException("world");
            if (blocks == null) throw new ArgumentNullException("blocks");
            EntityNames names = new EntityNames();
            names.RegisterWorld(world);
            using (MemoryStream stream = new MemoryStream())
            {
                using (Utf8JsonWriter json = new Utf8JsonWriter(stream, new JsonWriterOptions
                {
                    Indented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                }))
                {
                    json.WriteStartArray();
                    foreach (WorldBlock block in blocks)
                    {
                        if (block == null) continue;
                        json.WriteStartObject();
                        json.WriteString("path", GenerationLog.BlockPath(block));
                        json.WriteNumber("depth", block.Depth);
                        json.WriteString("scale", block.ScaleName);
                        json.WriteNumber("trueX", block.TrueX);
                        json.WriteNumber("trueY", block.TrueY);
                        json.WriteNumber("trueWidth", block.TrueWidth);
                        json.WriteNumber("trueHeight", block.TrueHeight);
                        json.WriteBoolean("hasChildren", block.ChildBlocks != null);
                        json.WriteStartObject("status");
                        LogData status = GenerationLog.StatusSnapshot(block.Status);
                        if (status != null)
                            foreach (KeyValuePair<string, object> field in status)
                            {
                                if (field.Value == null) continue;
                                if (field.Value is WorldEntity entity)
                                    json.WriteString(field.Key, (string.IsNullOrEmpty(entity.Name) ? "" : entity.Name + " ") + "(" + names.Of(entity) + ")");
                                else
                                {
                                    json.WritePropertyName(field.Key);
                                    GenerationLog.WriteValue(json, field.Value, names, 0);
                                }
                            }
                        json.WriteEndObject();
                        json.WriteStartArray("features");
                        foreach (GeographicFeature feature in world.FeaturesAt(block))
                            json.WriteStringValue(feature.Name + " (" + names.Of(feature) + ", " + feature.Type.Id + ")");
                        json.WriteEndArray();
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static void WriteBlock(Utf8JsonWriter json, WorldBlock block)
        {
            json.WriteStartObject("block");
            json.WriteString("path", GenerationLog.BlockPath(block));
            json.WriteNumber("depth", block.Depth);
            json.WriteString("scale", block.ScaleName);
            json.WriteNumber("trueX", block.TrueX);
            json.WriteNumber("trueY", block.TrueY);
            json.WriteNumber("trueWidth", block.TrueWidth);
            json.WriteNumber("trueHeight", block.TrueHeight);
            json.WriteBoolean("hasChildren", block.ChildBlocks != null);
            json.WriteEndObject();
        }

        private static void WriteNeighbours(Utf8JsonWriter json, World world, WorldBlock block, EntityNames names, HashSet<object> mentioned)
        {
            json.WriteStartArray("neighbours");
            if (block.Depth >= 1)
            {
                string[] directions = { "NW", "N", "NE", "W", null, "E", "SW", "S", "SE" };
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        WorldBlock n = Existing(world, block.Depth, block.TrueX + dx * block.TrueWidth + block.TrueWidth / 2, block.TrueY + dy * block.TrueHeight + block.TrueHeight / 2);
                        json.WriteStartObject();
                        json.WriteString("direction", directions[(dy + 1) * 3 + dx + 1]);
                        if (n == null) json.WriteNull("path");
                        else
                        {
                            json.WriteString("path", GenerationLog.BlockPath(n));
                            json.WritePropertyName("status");
                            Value(json, new LogData
                            {
                                { "WaterStatus", n.Status.WaterStatus }, { "Elevation", n.Status.Elevation },
                                { "Temperature", n.Status.Temperature }, { "Moisture", n.Status.Moisture },
                                { "Continent", n.Status.Continent }, { "Region", n.Status.Region }, { "Ocean", n.Status.Ocean },
                                { "Sea", n.Status.Sea }, { "Lake", n.Status.Lake }, { "Terrain", n.Status.Terrain }
                            }, names, mentioned);
                        }
                        json.WriteEndObject();
                    }
            }
            json.WriteEndArray();
        }

        // The existing block at a depth containing a point, without making any detail; null if there is none
        private static WorldBlock Existing(World world, int depth, int x, int y)
        {
            WorldBlock b = world.WorldBlock;
            if (x < b.TrueX || y < b.TrueY || x >= b.TrueXMax || y >= b.TrueYMax) return null;
            while (b.Depth < depth)
            {
                if (b.ChildBlocks == null) return null;
                int w = b.ChildBlocks.GetLength(0), h = b.ChildBlocks.GetLength(1);
                int cw = Math.Max(1, b.TrueWidth / w), ch = Math.Max(1, b.TrueHeight / h);
                int i = Math.Min(w - 1, (x - b.TrueX) / cw), j = Math.Min(h - 1, (y - b.TrueY) / ch);
                b = b.ChildBlocks[i, j];
            }
            return b;
        }

        private static void WriteChildren(Utf8JsonWriter json, WorldBlock block, EntityNames names, HashSet<object> mentioned)
        {
            if (block.ChildBlocks == null) { json.WriteNull("children"); return; }
            List<WorldBlock> children = block.ChildBlocks.Cast<WorldBlock>().ToList();
            json.WriteStartObject("children");
            json.WriteNumber("count", children.Count);
            json.WritePropertyName("water");
            Value(json, children.GroupBy(c => c.Status.WaterStatus).ToDictionary(g => (object)g.Key.ToString(), g => (object)g.Count()), names, mentioned);
            json.WritePropertyName("terrain");
            Value(json, children.Where(c => c.Status.Terrain != null).GroupBy(c => c.Status.Terrain.Name).OrderByDescending(g => g.Count())
                .ToDictionary(g => (object)g.Key, g => (object)g.Count()), names, mentioned);
            json.WritePropertyName("region");
            Value(json, children.Where(c => c.Status.Region != null).GroupBy(c => c.Status.Region).OrderByDescending(g => g.Count())
                .ToDictionary(g => (object)g.Key, g => (object)g.Count()), names, mentioned);
            // A map of the children, one character each, so odd shapes can be seen: '~' water, '.' land, ',' coastline
            json.WriteStartArray("waterMap");
            int w = block.ChildBlocks.GetLength(0), h = block.ChildBlocks.GetLength(1);
            for (int j = 0; j < h; j++)
            {
                StringBuilder row = new StringBuilder(w);
                for (int i = 0; i < w; i++)
                {
                    WorldBlockWaterStatus s = block.ChildBlocks[i, j].Status.WaterStatus;
                    row.Append(s == WorldBlockWaterStatus.Water ? '~' : s == WorldBlockWaterStatus.Coastline ? ',' : '.');
                }
                json.WriteStringValue(row.ToString());
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }

        private static void WriteTerrain(Utf8JsonWriter json, World world, WorldBlock block, EntityNames names, HashSet<object> mentioned)
        {
            TerrainModel model = (world.Detailer as ZoomDetail)?.Terrain;
            WorldBlockStatus status = block.Status;
            if (model == null || status.WaterStatus == WorldBlockWaterStatus.Water || status.Region == null
                || status.Elevation == null || status.Temperature == null || status.Moisture == null || status.Hydration == null || block.Depth < 1)
            {
                json.WriteNull("terrainNow");
                return;
            }
            var boundary = model.BoundaryBlend(block);
            TerrainSite site = new TerrainSite
            {
                Elevation = status.Elevation.Value,
                Temperature = status.Temperature.Value,
                Moisture = status.Moisture.Value,
                Hydration = status.Hydration.Value,
                Features = world.FeaturesAt(block),
                Boundary = boundary.Kind,
                BoundaryStrength = block.Depth <= 1 ? (double?)null : boundary.Strength
            };
            LogData explained = model.Explain(site, RegionPartitioner.Landscape(status.Terrain));
            explained.Add("terrain", status.Terrain);
            explained.Add("terrainLandscape", RegionPartitioner.LandscapeName(RegionPartitioner.Landscape(status.Terrain)));
            json.WritePropertyName("terrainNow");
            Value(json, explained, names, mentioned);
        }

        private static void WriteHistory(Utf8JsonWriter json, World world, WorldBlock block, EntityNames names, HashSet<object> mentioned, int maxHistory)
        {
            GenerationLog log = world.Log;
            json.WriteStartObject("log");
            if (log == null)
            {
                json.WriteString("level", "Off");
                json.WriteString("advice", "This world was made without a generation log, so there is no history. Generate the same seed and settings again with logging at Trace, focused on this block, then make the report again.");
            }
            else
            {
                json.WriteString("level", log.Level.ToString());
                json.WriteBoolean("blockRecorded", log.Wants(block));
                json.WriteNumber("dropped", log.DroppedCount);
                if (!log.Wants(block))
                    json.WriteString("advice", "The log did not record this block (" + (log.Level < LogLevel.Trace && block.Depth > 1 ? "blocks finer than the top level are recorded only at Trace level" : "it is outside the focus area") + "). Generate the same seed and settings again at Trace level focused on this block for its full history.");
            }
            json.WriteEndObject();

            json.WriteStartArray("history");
            if (log != null)
            {
                List<LogEvent> events = log.EventsFor(block).ToList();
                if (events.Count > maxHistory) events = events.Skip(events.Count - maxHistory).ToList();
                foreach (LogEvent e in events)
                {
                    Mention(e.Data, mentioned);
                    GenerationLog.WriteEvent(json, e, names);
                }
            }
            json.WriteEndArray();

            json.WriteStartArray("related");
            if (log != null)
            {
                WorldBlockStatus s = block.Status;
                HashSet<object> mine = new HashSet<object>(ReferenceEqualityComparer.Instance);
                foreach (object o in new object[] { s.Continent, s.Region, s.Ocean, s.Sea, s.Lake, s.Subregion, s.Plate }) if (o != null) mine.Add(o);
                foreach (GeographicFeature f in world.FeaturesAt(block)) mine.Add(f);
                foreach (LogEvent e in log.Events)
                {
                    if (e.Block != null || e.Kind == "step") continue;
                    if (!e.Data.Any(item => item.Value != null && mine.Contains(item.Value))) continue;
                    Mention(e.Data, mentioned);
                    GenerationLog.WriteEvent(json, e, names);
                }
            }
            json.WriteEndArray();
        }

        private static void Value(Utf8JsonWriter json, object value, EntityNames names, HashSet<object> mentioned)
        {
            Mention(value, mentioned);
            GenerationLog.WriteValue(json, value, names, 0);
        }

        // Notes the entities in a value, so the report lists them
        private static void Mention(object value, HashSet<object> mentioned, int depth = 0)
        {
            if (value == null || depth > 6) return;
            switch (value)
            {
                case WorldEntity e: mentioned.Add(e); return;
                case string _: return;
                case LogData data: foreach (KeyValuePair<string, object> item in data) Mention(item.Value, mentioned, depth + 1); return;
                case IDictionary d: foreach (DictionaryEntry item in d) { Mention(item.Key, mentioned, depth + 1); Mention(item.Value, mentioned, depth + 1); } return;
                case IEnumerable seq: foreach (object item in seq) Mention(item, mentioned, depth + 1); return;
            }
        }
    }
}
