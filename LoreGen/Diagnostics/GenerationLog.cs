using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

using LoreGen.Features;
using LoreGen.Terrains;
using LoreGen.WorldGen;

namespace LoreGen.Diagnostics
{
    /// <summary>
    /// How much a <see cref="GenerationLog"/> records. Each level includes everything the ones below it record.
    /// </summary>
    public enum LogLevel
    {
        /// <summary>Nothing: no log is made at all, and generation runs at full speed.</summary>
        Off = 0,

        /// <summary>The steps and how long they took, and a summary of what the world contains at the end.</summary>
        Summary = 1,

        /// <summary>
        /// Also world-wide decisions (sea level, oceans, regions and their biomes, features) and, for top-level (1000 km)
        /// blocks, every decision and every change to their status.
        /// </summary>
        Decisions = 2,

        /// <summary>
        /// Also the decisions and status changes of blocks at every depth, including those made when zooming in. Use a
        /// <see cref="LogFocus"/> to keep this to the part of the world you are looking into: without one it records
        /// millions of events and is cut off at <see cref="GenerationLog.MaxEvents"/>.
        /// </summary>
        Trace = 3
    }

    /// <summary>
    /// The part of the world a log records block-level events for: a rectangle in true (100 m) units. Blocks of any depth
    /// that overlap it are recorded.
    /// </summary>
    public sealed class LogFocus
    {
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }

        public LogFocus(int x, int y, int width, int height)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(width <= 0 ? "width" : "height", "A focus area must have a positive size.");
            X = x; Y = y; Width = width; Height = height;
        }

        /// <summary>
        /// The area of a block, widened by <paramref name="margin"/> blocks of its own size on every side, so the blocks
        /// around it (which its children take their terrain and borders from) are recorded too.
        /// </summary>
        public static LogFocus Around(WorldBlock block, int margin = 1)
        {
            if (block == null) throw new ArgumentNullException("block");
            return new LogFocus(block.TrueX - margin * block.TrueWidth, block.TrueY - margin * block.TrueHeight,
                (2 * margin + 1) * block.TrueWidth, (2 * margin + 1) * block.TrueHeight);
        }

        /// <summary>Whether a block overlaps the area.</summary>
        public bool Overlaps(WorldBlock block)
        {
            return block.TrueX < X + Width && block.TrueXMax > X && block.TrueY < Y + Height && block.TrueYMax > Y;
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "x={0} y={1} w={2} h={3}", X, Y, Width, Height);
        }
    }

    /// <summary>
    /// Named values attached to a log event, kept in the order they were added. Values may be numbers, strings, booleans,
    /// enums, blocks, world entities, terrains, biomes, nested LogData, dictionaries with string keys, or sequences of any
    /// of these. Pass copies of collections that will change later: values are only turned into text when the log is
    /// written.
    /// </summary>
    public sealed class LogData : IEnumerable<KeyValuePair<string, object>>
    {
        private readonly List<KeyValuePair<string, object>> items = new List<KeyValuePair<string, object>>();

        public int Count { get { return items.Count; } }

        /// <summary>
        /// Whether null values are written. Usually they are left out to keep the log small (a missing key means null),
        /// but where a null says something, as in a status change from or to nothing, they are kept.
        /// </summary>
        public bool KeepNulls { get; set; }

        public void Add(string key, object value)
        {
            items.Add(new KeyValuePair<string, object>(key, value));
        }

        /// <summary>Sets a value, replacing any already there under the same key.</summary>
        public void Set(string key, object value)
        {
            for (int i = 0; i < items.Count; i++)
                if (items[i].Key == key) { items[i] = new KeyValuePair<string, object>(key, value); return; }
            items.Add(new KeyValuePair<string, object>(key, value));
        }

        public object this[string key]
        {
            get
            {
                foreach (KeyValuePair<string, object> item in items) if (item.Key == key) return item.Value;
                return null;
            }
        }

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator() { return items.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return items.GetEnumerator(); }
    }

    /// <summary>
    /// One thing that happened while a world was generated.
    /// </summary>
    public sealed class LogEvent
    {
        /// <summary>Position in the log, from 1.</summary>
        public int Seq { get; internal set; }

        /// <summary>The generation step it happened in (as shown in the progress bar), or "Zoom" for detail made later.</summary>
        public string Step { get; internal set; }

        /// <summary>The nested phases of the code it happened in, outermost first, joined with " > ".</summary>
        public string Phase { get; internal set; }

        /// <summary>What kind of event: step, set, decision, create, note or warn.</summary>
        public string Kind { get; internal set; }

        /// <summary>What it is about, such as "terrain", "biome" or a status field name.</summary>
        public string Topic { get; internal set; }

        /// <summary>The block it is about, if any.</summary>
        public WorldBlock Block { get; internal set; }

        /// <summary>A sentence saying what happened.</summary>
        public string Message { get; internal set; }

        /// <summary>The inputs, alternatives and result.</summary>
        public LogData Data { get; } = new LogData();

        internal bool Discarded;

        /// <summary>Adds a named value to the event's data, and returns the event so calls can be chained.</summary>
        public LogEvent With(string key, object value)
        {
            if (!Discarded) Data.Add(key, value);
            return this;
        }
    }

    /// <summary>
    /// A structured record of how one world was generated: which steps ran, what was decided and why, and how each
    /// recorded block's status changed along the way. Turn it on with <see cref="Simulation.SimEngineConfiguration.LogLevel"/>
    /// before starting a generation; the finished world keeps it (<see cref="World.Log"/>), and goes on adding to it as
    /// detail is made when zooming in. Write it out with <see cref="WriteJsonLines"/>, or describe one block with
    /// <see cref="BlockReport"/>.
    ///
    /// Logging never draws random numbers or changes the world, so a world made with any level of logging is identical
    /// to one made without it. Because worlds are reproducible from their seed, the usual way to look into an odd spot is
    /// to generate the same seed and settings again at Trace level, focused on that spot.
    /// </summary>
    public sealed class GenerationLog
    {
        /// <summary>The format of the written log, bumped whenever its shape changes.</summary>
        public const int FormatVersion = 1;

        /// <summary>Step name used for events that happen after generation, as detail is made when zooming in.</summary>
        public const string ZoomStep = "Zoom";

        private readonly List<LogEvent> events = new List<LogEvent>();
        private readonly List<string> phases = new List<string>();
        private readonly List<StepRecord> steps = new List<StepRecord>();
        private readonly Dictionary<string, int> dropped = new Dictionary<string, int>();
        private string phaseText = "";

        private sealed class StepRecord
        {
            public string Name;
            public double Milliseconds;
            public int FirstSeq, Events;
        }

        public GenerationLog(LogLevel level, LogFocus focus = null)
        {
            Level = level;
            Focus = focus;
        }

        /// <summary>How much is recorded.</summary>
        public LogLevel Level { get; }

        /// <summary>The part of the world block-level events are recorded for, or null for all of it.</summary>
        public LogFocus Focus { get; }

        /// <summary>
        /// Path of the block this log was traced around, if a tool set one (see <see cref="Simulation.WorldConfig.TracedBlock"/>).
        /// Only written into the log's config; it changes nothing that is recorded.
        /// </summary>
        public string TracedBlock { get; set; }

        /// <summary>
        /// The most events kept. Once it is reached further events are counted but not kept, and the summary says how many
        /// of each kind were lost.
        /// </summary>
        public int MaxEvents { get; set; } = 400_000;

        /// <summary>The events, in order.</summary>
        public IReadOnlyList<LogEvent> Events { get { return events; } }

        /// <summary>How many events were not kept because <see cref="MaxEvents"/> was reached.</summary>
        public int DroppedCount { get { return dropped.Values.Sum(); } }

        /// <summary>The step running now (see <see cref="LogEvent.Step"/>).</summary>
        public string CurrentStep { get; private set; } = "Setup";

        /// <summary>Whether the log records things at this level.</summary>
        public bool Wants(LogLevel level)
        {
            return level != LogLevel.Off && Level >= level;
        }

        /// <summary>
        /// Whether the log records decisions and status changes for this block: top-level and coarser blocks from
        /// Decisions level, finer blocks at Trace level; in either case only within the focus area, if there is one.
        /// </summary>
        public bool Wants(WorldBlock block)
        {
            if (block == null || Level < LogLevel.Decisions) return false;
            if (Level < LogLevel.Trace && block.Depth > 1) return false;
            return Focus == null || Focus.Overlaps(block);
        }

        /// <summary>
        /// Whether the log would want a block of this depth and area (in true units), for code that works on grids of
        /// values before the blocks themselves exist.
        /// </summary>
        public bool Wants(int depth, int x, int y, int width, int height)
        {
            if (Level < LogLevel.Decisions) return false;
            if (Level < LogLevel.Trace && depth > 1) return false;
            return Focus == null || (x < Focus.X + Focus.Width && x + width > Focus.X && y < Focus.Y + Focus.Height && y + height > Focus.Y);
        }

        /// <summary>
        /// Records an event and returns it, so data can be added with <see cref="LogEvent.With"/>. Callers check
        /// <see cref="Wants(LogLevel)"/> or <see cref="Wants(WorldBlock)"/> first, so no work is done for events that are not wanted.
        /// </summary>
        public LogEvent Add(string kind, string topic, string message, WorldBlock block = null)
        {
            if (events.Count >= MaxEvents)
            {
                dropped[kind] = (dropped.TryGetValue(kind, out int count) ? count : 0) + 1;
                return new LogEvent { Discarded = true };
            }
            LogEvent e = new LogEvent
            {
                Seq = events.Count + 1,
                Step = CurrentStep,
                Phase = phaseText,
                Kind = kind,
                Topic = topic,
                Message = message,
                Block = block
            };
            events.Add(e);
            if (steps.Count > 0) steps[steps.Count - 1].Events++;
            return e;
        }

        /// <summary>Records a decision: what was chosen, with its inputs and alternatives added as data.</summary>
        public LogEvent Decision(string topic, string message, WorldBlock block = null)
        {
            return Add("decision", topic, message, block);
        }

        /// <summary>Records a remark that is not a decision.</summary>
        public LogEvent Note(string topic, string message, WorldBlock block = null)
        {
            return Add("note", topic, message, block);
        }

        /// <summary>Records something that looks wrong or unusual: a fallback taken, a limit reached.</summary>
        public LogEvent Warn(string topic, string message, WorldBlock block = null)
        {
            return Add("warn", topic, message, block);
        }

        /// <summary>
        /// Records a change to one of a block's status fields, if the block is wanted and the value really changed.
        /// Called by <see cref="WorldBlockStatus"/>.
        /// </summary>
        internal void StatusChanged(WorldBlock block, string field, object from, object to)
        {
            if (Equals(from, to) || !Wants(block)) return;
            LogEvent e = Add("set", field, null, block);
            e.Data.KeepNulls = true;
            e.With("from", from).With("to", to);
        }

        /// <summary>
        /// Starts a named phase within the current step, ended by disposing what it returns. Phases nest, and every event
        /// records the phases it happened in, so it can be traced to the code that made it. <c>using (log?.Phase("x"))</c>
        /// works with no log.
        /// </summary>
        public IDisposable Phase(string name)
        {
            phases.Add(name);
            phaseText = string.Join(" > ", phases);
            return new PhaseScope(this, phases.Count);
        }

        private sealed class PhaseScope : IDisposable
        {
            private readonly GenerationLog log;
            private readonly int depth;
            private bool done;
            public PhaseScope(GenerationLog log, int depth) { this.log = log; this.depth = depth; }
            public void Dispose()
            {
                if (done) return;
                done = true;
                if (log.phases.Count >= depth) log.phases.RemoveRange(depth - 1, log.phases.Count - depth + 1);
                log.phaseText = string.Join(" > ", log.phases);
            }
        }

        /// <summary>Marks the start of a generation step.</summary>
        internal void BeginStep(string name)
        {
            CurrentStep = name;
            phases.Clear();
            phaseText = "";
            steps.Add(new StepRecord { Name = name, FirstSeq = events.Count + 1 });
            if (Wants(LogLevel.Summary)) Add("step", "begin", "Step '" + name + "' started.");
        }

        /// <summary>Marks the end of the current generation step.</summary>
        internal void EndStep(TimeSpan elapsed)
        {
            if (steps.Count == 0) return;
            StepRecord step = steps[steps.Count - 1];
            step.Milliseconds = elapsed.TotalMilliseconds;
            if (Wants(LogLevel.Summary)) Add("step", "end", "Step '" + step.Name + "' finished.").With("ms", Math.Round(elapsed.TotalMilliseconds, 1));
        }

        /// <summary>
        /// Marks that generation is over: later events come from detail made when zooming in, and are put under the
        /// step <see cref="ZoomStep"/>.
        /// </summary>
        internal void EndGeneration()
        {
            CurrentStep = ZoomStep;
            phases.Clear();
            phaseText = "";
        }

        /// <summary>The events about a block, its ancestors (whose decisions it inherits) and, optionally, its descendants.</summary>
        public IEnumerable<LogEvent> EventsFor(WorldBlock block, bool ancestors = true, bool descendants = false)
        {
            HashSet<WorldBlock> chain = new HashSet<WorldBlock>();
            for (WorldBlock b = block; b != null; b = ancestors ? b.ParentBlock : null) chain.Add(b);
            foreach (LogEvent e in events)
            {
                if (e.Block == null) continue;
                if (chain.Contains(e.Block)) { yield return e; continue; }
                if (descendants)
                    for (WorldBlock b = e.Block.ParentBlock; b != null; b = b.ParentBlock)
                        if (b == block) { yield return e; break; }
            }
        }

        // ---- Writing --------------------------------------------------------------------------------------------

        /// <summary>
        /// Text at the top of every written log explaining how to read it, for people and for an AI asked to find the
        /// cause of something odd in a world.
        /// </summary>
        public const string Readme =
            "LoreGen world generation log, JSON Lines: one JSON object per line. The first line (type=header) says which world this is " +
            "(seed, generator, version, settings: the same values always give the same world; 'config' holds them as a LoreGen world " +
            "config, which can be imported to generate the same world again) and what was recorded. The last line " +
            "(type=summary) lists every entity mentioned with its final name and size, the steps with their timings, and any events lost " +
            "to the event limit. Every other line is an event, in the order it happened, with: seq (position), step (the generation step, " +
            "or 'Zoom' for detail made later when someone zoomed in), phase (the code within the step, outermost first, joined by ' > '), " +
            "kind, topic, block, msg and data. Kinds: step (a step began or ended), set (a block's status field, named by topic, changed " +
            "from data.from to data.to), decision (something was chosen; data holds the inputs, the alternatives considered and the " +
            "result), create (an entity was made), note, and warn (a fallback or limit was hit). Blocks are named by their path from the " +
            "top: '12,7' is column 12, row 7 of the top-level grid (1000 km blocks), '12,7/3,4' is child 3,4 of that block (100 km), and " +
            "so on down to 100 m at depth 5. Entities are named Type#n (Continent#1, Region#14, Feature#3...); the summary gives their " +
            "names. A block's status at any point is its last 'set' for each field before then; a child block starts as a copy of its " +
            "parent's status. To explain why a block looks the way it does, follow its set events and the decisions just before each one, " +
            "and those of its ancestors.";

        /// <summary>
        /// What each decision topic means and how the generator makes that choice, written once in the header so events
        /// can stay short.
        /// </summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> Topics = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("sea-level", "The elevation field's value below which blocks are water, chosen as the percentile that leaves landFraction of the map as land. Elevations are then rescaled to 0..1 above sea level and -1..0 below."),
            new KeyValuePair<string, string>("land-or-water", "A top-level block changed between land and water while tidying: specks smaller than MinLandmassBlocks sink, water between landmasses touching only at a corner is raised, and enclosed water smaller than MinSeaBlocks is filled."),
            new KeyValuePair<string, string>("region-count", "How many regions the whole world aims for; each continent gets a share by area (at least one)."),
            new KeyValuePair<string, string>("region-partition", "A continent's blocks are split into connected regions grown from seeds, where crossing between landscapes or feature edges costs extra, so borders follow them."),
            new KeyValuePair<string, string>("biome", "A region's biome: the one closest to the region's average temperature class, precipitation class and contour (from mean elevation plus its spread), less a bonus for how much of the region's terrain the biome's usual mix includes. Ties are broken at random. candidates lists the closest with their distances."),
            new KeyValuePair<string, string>("landscape-smoothing", "Top-level only: a block takes the landscape most of its 8 neighbours under the same features have, if at least 3 have it, more than have its own, and it fits at least (1 - TerrainSmoothing) as well as its own. Two passes."),
            new KeyValuePair<string, string>("terrain", "A land block's terrain. inputs are what it was judged on; targets are the relief (0-4), wetness and tree cover (0-1) its terrain should have after features and plate boundaries push them; every terrain gets a score = climate fit (distance from its climate's ideal temperature and moisture) x type fit (distance from the targets), boosted for terrain that belongs to a feature on the block. Scores summed by landscape give landscapeFits; the block uses the best landscape (or, at top level, the smoothed one; or when zooming in, the parent's landscape if it fits at least (1 - TerrainSmoothing) as well). The terrain is then drawn from that landscape's candidates in proportion to score (share), using roll (0-1) fixed by seed and position. When zooming in, the parent's terrain is kept where keepRoll < keepShare, and terrains scoring under a tenth of the landscape's best are not drawn. otherLandscapes lists the best terrains of other landscapes."),
            new KeyValuePair<string, string>("fine-cell", "How CoastalDetail made a sub-block of a detailed top-level block: interpolated is the coarse elevation blended between block centres; near coasts, coastBendShift moves the shoreline by noise (scaled by slope, fading two blocks from the shore) and wiggle adds fractal noise; ridgedRelief and desertRelief add relief on high ground and deserts without changing land/water. landFromNoise is the result, then cleanup lists clean-up passes that flipped it (unanchored land or water, continent separation, lakes); finalLand is what it became. The region comes from the nearest land block, or near region borders from the nearest land block centre to a noise-nudged position, and regionReassigned notes when KeepRegionsConnected moved it."),
            new KeyValuePair<string, string>("block", "A block made when zooming in, with the status it started from (worked out from the blocks around its parent, not copied)."),
        };

        /// <summary>
        /// Writes the log as JSON Lines: a header line, one line per event, and a summary line (see <see cref="Readme"/>).
        /// </summary>
        /// <param name="writer">Where to write</param>
        /// <param name="world">The world the log is of, for the header and summary (may be null if generation failed)</param>
        public void WriteJsonLines(TextWriter writer, World world)
        {
            if (writer == null) throw new ArgumentNullException("writer");
            EntityNames names = new EntityNames();
            if (world != null) names.RegisterWorld(world); // numbered in the world's own order, so ids are stable

            WriteLine(writer, json => WriteHeader(json, world));
            foreach (LogEvent e in events) WriteLine(writer, json => WriteEvent(json, e, names));
            WriteLine(writer, json => WriteSummary(json, world, names));
        }

        /// <summary>The log as JSON Lines text (see <see cref="WriteJsonLines"/>).</summary>
        public string ToJsonLines(World world)
        {
            StringWriter writer = new StringWriter(CultureInfo.InvariantCulture);
            WriteJsonLines(writer, world);
            return writer.ToString();
        }

        private static void WriteLine(TextWriter writer, Action<Utf8JsonWriter> write)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                using (Utf8JsonWriter json = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                    write(json);
                writer.Write(Encoding.UTF8.GetString(stream.ToArray()));
                writer.Write('\n');
            }
        }

        private void WriteHeader(Utf8JsonWriter json, World world)
        {
            json.WriteStartObject();
            json.WriteString("type", "header");
            json.WriteNumber("format", FormatVersion);
            json.WriteString("readme", Readme);
            json.WriteStartObject("topics");
            foreach (KeyValuePair<string, string> topic in Topics) json.WriteString(topic.Key, topic.Value);
            json.WriteEndObject();
            json.WriteString("library", Simulation.SimEngine.Version);
            if (world != null)
            {
                // Everything needed to generate this world (and this log) again; see WorldConfig
                json.WritePropertyName("config");
                Simulation.WorldConfig.FromWorld(world).WriteTo(json);
                json.WriteNumber("seed", world.SimEngine.Rnd.Seed);
                json.WriteString("generator", world.GeneratorId);
                json.WriteString("generatorVersion", world.GeneratorVersion);
                json.WriteString("languageStyle", world.LanguageStyle.ToString());
                json.WriteStartObject("settings");
                if (world.GeneratorSettings != null)
                    foreach (KeyValuePair<string, double> s in world.GeneratorSettings.OrderBy(s => s.Key, StringComparer.Ordinal))
                        WriteNumber(json, s.Key, s.Value);
                json.WriteEndObject();
                if (world.WorldBlock != null)
                {
                    json.WriteStartObject("grid");
                    json.WriteNumber("columns", world.WorldBlock.Width);
                    json.WriteNumber("rows", world.WorldBlock.Height);
                    json.WriteString("topBlockSize", world.WorldBlock.ChildBlocks != null ? world.WorldBlock.ChildBlocks[0, 0].ScaleName : null);
                    json.WriteNumber("trueWidth", world.WorldBlock.TrueWidth);
                    json.WriteNumber("trueHeight", world.WorldBlock.TrueHeight);
                    json.WriteEndObject();
                }
            }
            json.WriteString("level", Level.ToString());
            if (Focus != null)
            {
                json.WriteStartObject("focus");
                json.WriteNumber("x", Focus.X);
                json.WriteNumber("y", Focus.Y);
                json.WriteNumber("width", Focus.Width);
                json.WriteNumber("height", Focus.Height);
                json.WriteString("units", "true units of 100 m; blocks overlapping this rectangle have block-level events");
                json.WriteEndObject();
            }
            else json.WriteNull("focus");
            json.WriteNumber("events", events.Count);
            json.WriteNumber("dropped", DroppedCount);
            json.WriteEndObject();
        }

        internal static void WriteEvent(Utf8JsonWriter json, LogEvent e, EntityNames names)
        {
            json.WriteStartObject();
            json.WriteNumber("seq", e.Seq);
            json.WriteString("step", e.Step);
            if (!string.IsNullOrEmpty(e.Phase)) json.WriteString("phase", e.Phase);
            json.WriteString("kind", e.Kind);
            if (e.Topic != null) json.WriteString("topic", e.Topic);
            if (e.Block != null) json.WriteString("block", BlockPath(e.Block));
            if (e.Message != null) json.WriteString("msg", e.Message);
            if (e.Data.Count > 0)
            {
                json.WritePropertyName("data");
                WriteValue(json, e.Data, names, 0);
            }
            json.WriteEndObject();
        }

        private void WriteSummary(Utf8JsonWriter json, World world, EntityNames names)
        {
            json.WriteStartObject();
            json.WriteString("type", "summary");
            json.WriteStartArray("steps");
            foreach (StepRecord step in steps)
            {
                json.WriteStartObject();
                json.WriteString("name", step.Name);
                json.WriteNumber("ms", Math.Round(step.Milliseconds, 1));
                json.WriteNumber("firstSeq", step.FirstSeq);
                json.WriteNumber("events", step.Events);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartObject("eventsByKind");
            foreach (IGrouping<string, LogEvent> kind in events.GroupBy(e => e.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
                json.WriteNumber(kind.Key, kind.Count());
            json.WriteEndObject();
            json.WriteStartObject("droppedByKind");
            foreach (KeyValuePair<string, int> d in dropped.OrderBy(d => d.Key, StringComparer.Ordinal)) json.WriteNumber(d.Key, d.Value);
            json.WriteEndObject();
            json.WriteStartArray("entities");
            foreach (KeyValuePair<object, string> entity in names.All)
            {
                json.WriteStartObject();
                json.WriteString("id", entity.Value);
                DescribeEntity(json, entity.Key, names);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }

        internal static void DescribeEntity(Utf8JsonWriter json, object entity, EntityNames names)
        {
            WorldEntity named = entity as WorldEntity;
            if (named != null) json.WriteString("name", named.Name);
            switch (entity)
            {
                case Continent c:
                    json.WriteNumber("blocks", c.ContinentArea?.Area() ?? 0);
                    json.WriteNumber("regions", c.Regions?.Count ?? 0);
                    break;
                case Region r:
                    json.WriteString("continent", names.Of(r.Continent));
                    json.WriteString("biome", r.Biome?.Name);
                    json.WriteNumber("blocks", r.RegionArea?.Area() ?? 0);
                    break;
                case Ocean o:
                    json.WriteNumber("blocks", o.OceanArea?.Area() ?? 0);
                    break;
                case Sea s:
                    json.WriteString("continent", names.Of(s.Continent));
                    json.WriteNumber("blocks", s.SeaBlock?.Area() ?? 0);
                    break;
                case GeographicFeature f:
                    json.WriteString("featureType", f.Type.Id);
                    json.WriteString("scope", f.Scope.ToString());
                    json.WriteNumber("depth", f.Depth);
                    json.WriteNumber("blocks", f.Footprint.Count);
                    if (f.Parent != null) json.WriteString("parent", names.Of(f.Parent));
                    break;
                case TectonicPlate p:
                    json.WriteNumber("number", p.Number);
                    json.WriteBoolean("continental", p.Continental);
                    json.WriteNumber("blocks", p.Blocks.Count);
                    break;
            }
        }

        private static void WriteNumber(Utf8JsonWriter json, string name, double value)
        {
            json.WritePropertyName(name);
            WriteNumberValue(json, value);
        }

        private static void WriteNumberValue(Utf8JsonWriter json, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) json.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
            else if (value == Math.Floor(value) && Math.Abs(value) < 1e15) json.WriteNumberValue((long)value);
            else if (Math.Abs(value) >= 1e-3) json.WriteNumberValue(Math.Round(value, 4));
            else json.WriteNumberValue(double.Parse(value.ToString("G3", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
        }

        internal static void WriteValue(Utf8JsonWriter json, object value, EntityNames names, int depth)
        {
            if (depth > 8) { json.WriteStringValue("…"); return; }
            switch (value)
            {
                case null: json.WriteNullValue(); return;
                case string s: json.WriteStringValue(s); return;
                case bool b: json.WriteBooleanValue(b); return;
                case int i: json.WriteNumberValue(i); return;
                case long l: json.WriteNumberValue(l); return;
                case double d: WriteNumberValue(json, d); return;
                case float f: WriteNumberValue(json, f); return;
                case Enum en: json.WriteStringValue(en.ToString()); return;
                case WorldBlock block: json.WriteStringValue(BlockPath(block)); return;
                case Terrain t: json.WriteStringValue(t.Name); return;
                case Biome bi: json.WriteStringValue(bi.Name); return;
                case FeatureType ft: json.WriteStringValue(ft.Id); return;
                case WorldEntity entity: json.WriteStringValue(names.Of(entity)); return;
                case LogData data:
                    json.WriteStartObject();
                    foreach (KeyValuePair<string, object> item in data)
                    {
                        if (item.Value == null && !data.KeepNulls) continue;
                        json.WritePropertyName(item.Key);
                        WriteValue(json, item.Value, names, depth + 1);
                    }
                    json.WriteEndObject();
                    return;
                case IDictionary dictionary:
                    json.WriteStartObject();
                    foreach (DictionaryEntry item in dictionary)
                    {
                        json.WritePropertyName(KeyText(item.Key, names));
                        WriteValue(json, item.Value, names, depth + 1);
                    }
                    json.WriteEndObject();
                    return;
                case IEnumerable sequence:
                    json.WriteStartArray();
                    foreach (object item in sequence) WriteValue(json, item, names, depth + 1);
                    json.WriteEndArray();
                    return;
                default:
                    json.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                    return;
            }
        }

        private static string KeyText(object key, EntityNames names)
        {
            switch (key)
            {
                case WorldBlock block: return BlockPath(block);
                case Terrain t: return t.Name;
                case Biome b: return b.Name;
                case WorldEntity e: return names.Of(e);
                default: return Convert.ToString(key, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// The fields of a block's status that decide what it is, for logging a block's starting point.
        /// </summary>
        public static LogData StatusSnapshot(WorldBlockStatus status)
        {
            if (status == null) return null;
            return new LogData
            {
                { "WaterStatus", status.WaterStatus },
                { "Elevation", status.Elevation },
                { "Temperature", status.Temperature },
                { "Moisture", status.Moisture },
                { "Hydration", status.Hydration },
                { "Continent", status.Continent },
                { "Region", status.Region },
                { "Subregion", status.Subregion },
                { "Ocean", status.Ocean },
                { "Sea", status.Sea },
                { "Lake", status.Lake },
                { "Plate", status.Plate },
                { "Terrain", status.Terrain }
            };
        }

        /// <summary>
        /// Where a set of blocks lies: the range of top-level grid columns and rows it spans, and its rectangle in true
        /// (100 m) units.
        /// </summary>
        public static LogData Bounds(IEnumerable<WorldBlock> blocks)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, top = 0;
            foreach (WorldBlock b in blocks)
            {
                minX = Math.Min(minX, b.TrueX); minY = Math.Min(minY, b.TrueY);
                maxX = Math.Max(maxX, b.TrueXMax); maxY = Math.Max(maxY, b.TrueYMax);
                if (top == 0) top = TopBlockSize(b);
            }
            if (minX == int.MaxValue) return null;
            LogData data = new LogData();
            if (top > 0)
            {
                data.Add("cols", (minX / top) + "-" + ((maxX - 1) / top));
                data.Add("rows", (minY / top) + "-" + ((maxY - 1) / top));
            }
            data.Add("x", minX);
            data.Add("y", minY);
            data.Add("w", maxX - minX);
            data.Add("h", maxY - minY);
            return data;
        }

        // The width of a top-level block in true units (the last column and row of the grid take up any remainder, so this
        // is the usual width, not that of any one block)
        private static int TopBlockSize(WorldBlock block)
        {
            return block.SimEngine?.SimData != null ? block.SimEngine.SimData.WorldRules.ZoomScaleLarge : 0;
        }

        /// <summary>
        /// A block's name in the log: the grid position of it and each of its ancestors below the world block, from the top,
        /// such as "12,7/3,4". The world block itself is "world".
        /// </summary>
        public static string BlockPath(WorldBlock block)
        {
            if (block == null) return null;
            if (block.ParentBlock == null) return "world";
            List<string> parts = new List<string>(block.Depth);
            for (WorldBlock b = block; b.ParentBlock != null; b = b.ParentBlock)
                parts.Add(b.X.ToString(CultureInfo.InvariantCulture) + "," + b.Y.ToString(CultureInfo.InvariantCulture));
            parts.Reverse();
            return string.Join("/", parts);
        }

        /// <summary>Finds a block by its <see cref="BlockPath"/>, making detail on the way if need be. Null if there is no such block.</summary>
        public static WorldBlock FindBlock(World world, string path)
        {
            if (world == null || string.IsNullOrWhiteSpace(path)) return null;
            if (path.Trim() == "world") return world.WorldBlock;
            WorldBlock block = world.WorldBlock;
            foreach (string part in path.Trim().Split('/'))
            {
                string[] xy = part.Split(',');
                if (xy.Length != 2 || !int.TryParse(xy[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                    || !int.TryParse(xy[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) return null;
                if (!world.EnsureChildren(block)) return null;
                if (x < 0 || y < 0 || x >= block.ChildBlocks.GetLength(0) || y >= block.ChildBlocks.GetLength(1)) return null;
                block = block.ChildBlocks[x, y];
            }
            return block;
        }
    }

    /// <summary>
    /// Short stable names for the entities in a written log (Continent#1, Region#14...), numbered in the world's own
    /// order so the same world always gives the same names.
    /// </summary>
    internal sealed class EntityNames
    {
        private readonly Dictionary<object, string> ids = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, int> counts = new Dictionary<string, int>();
        private readonly List<KeyValuePair<object, string>> order = new List<KeyValuePair<object, string>>();

        public IReadOnlyList<KeyValuePair<object, string>> All { get { return order; } }

        public void RegisterWorld(World world)
        {
            foreach (Continent continent in world.Continents)
            {
                Of(continent);
                if (continent.Regions != null) foreach (Region region in continent.Regions) Of(region);
                if (continent.Seas != null) foreach (Sea sea in continent.Seas) Of(sea);
            }
            foreach (Ocean ocean in world.Oceans) Of(ocean);
            foreach (GeographicFeature feature in world.Features) Of(feature);
            foreach (TectonicPlate plate in world.Plates) Of(plate);
        }

        public string Of(object entity)
        {
            if (entity == null) return null;
            if (ids.TryGetValue(entity, out string id)) return id;
            string type = entity is GeographicFeature ? "Feature" : entity is TectonicPlate ? "Plate" : entity.GetType().Name;
            int n = (counts.TryGetValue(type, out int c) ? c : 0) + 1;
            counts[type] = n;
            id = type + "#" + n.ToString(CultureInfo.InvariantCulture);
            ids[entity] = id;
            order.Add(new KeyValuePair<object, string>(entity, id));
            return id;
        }
    }
}
