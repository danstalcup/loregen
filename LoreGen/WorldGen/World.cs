using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using LoreGen.Randomizer;
using LoreGen.Simulation;

namespace LoreGen.WorldGen
{
    /// <summary>
    /// A simulated world
    /// </summary>
    public class World : WorldEntity
    {
        /// <summary>
        /// World name
        /// </summary>
        public SimEngine SimEngine;
        /// <summary>
        /// Collection of the world's continents
        /// </summary>
        public List<Continent> Continents;
        
        /// <summary>
        /// Collection of the world's oceans
        /// </summary>
        public List<Ocean> Oceans;

        /// <summary>
        /// Block encompassing the whole simulated world
        /// </summary>
        public WorldBlock WorldBlock;

        /// <summary>
        /// The plates of the world's crust, for generators that model plate tectonics (empty for those that don't).
        /// </summary>
        public List<TectonicPlate> Plates = new List<TectonicPlate>();

        private readonly List<Features.GeographicFeature> features = new List<Features.GeographicFeature>();
        private Features.FeatureIndex featureIndex;

        /// <summary>
        /// The world's geographic features (mountain ranges, deserts, lakes...), in the order they were added. A world may
        /// have none. Add features with <see cref="AddFeature"/>.
        /// </summary>
        public IReadOnlyList<Features.GeographicFeature> Features { get { return features; } }

        /// <summary>
        /// Adds a geographic feature to the world.
        /// </summary>
        /// <exception cref="ArgumentException">The feature belongs to another world or was already added</exception>
        public void AddFeature(Features.GeographicFeature feature)
        {
            if (feature == null) throw new ArgumentNullException("feature");
            if (feature.World != this) throw new ArgumentException("That feature belongs to another world.", "feature");
            if (features.Contains(feature)) throw new ArgumentException("That feature was already added.", "feature");
            features.Add(feature);
            featureIndex?.Add(feature);
            Diagnostics.GenerationLog log = SimEngine?.Log;
            if (log != null && log.Wants(Diagnostics.LogLevel.Decisions))
            {
                var blocks = feature.Footprint.Blocks;
                log.Add("create", "feature", "Added " + feature.Type.Id + " feature '" + feature.Name + "' of " + blocks.Count + " blocks.")
                    .With("feature", feature)
                    .With("featureType", feature.Type)
                    .With("scope", feature.Scope)
                    .With("depth", feature.Depth)
                    .With("blocks", blocks.Count)
                    .With("parent", feature.Parent)
                    .With("bounds", Diagnostics.GenerationLog.Bounds(blocks))
                    .With("spine", feature.Spine.Count > 0 ? (object)feature.Spine.Count : null);
            }
        }

        /// <summary>
        /// The features covering a block, at any depth, in the order they were added. For a block coarser than a feature's
        /// scope, a feature counts if any of it lies inside the block (see <see cref="Features.FeatureFootprint.Contains"/>).
        /// </summary>
        public IReadOnlyList<Features.GeographicFeature> FeaturesAt(WorldBlock block)
        {
            if (block == null || features.Count == 0) return Array.Empty<Features.GeographicFeature>();
            if (featureIndex == null) featureIndex = new Features.FeatureIndex(features);
            return featureIndex.At(block);
        }

        /// <summary>
        /// Makes the finer detail inside blocks when someone zooms in (see <see cref="EnsureChildren"/>). Set by generators
        /// that can work it out from the world they made; null for those that can't, which then fill new children with
        /// copies of their parent.
        /// </summary>
        public IBlockDetailer Detailer { get; set; }

        /// <summary>
        /// Makes sure a block has its grid of children, making them if need be. Use this rather than
        /// <see cref="WorldBlock.InitializeChildBlocks"/> so the world's <see cref="Detailer"/> fills them in. Children are
        /// made only once; with a detailer they are the same whatever order blocks are zoomed into.
        /// </summary>
        /// <returns>True if the block has children, false if it is too small to have any</returns>
        public bool EnsureChildren(WorldBlock block)
        {
            if (block == null) throw new ArgumentNullException("block");
            if (block.ChildBlocks != null) return true;
            if (!block.CanSubdivide) return false;
            using (UseLog(log => log.Wants(block) ? "Detail of " + Diagnostics.GenerationLog.BlockPath(block) : null))
            {
                if (Detailer != null) Detailer.CreateChildren(block);
                else block.InitializeChildBlocks();
            }
            return block.ChildBlocks != null;
        }

        /// <summary>
        /// The log of how this world was made, if it was made with logging on (see
        /// <see cref="Simulation.SimEngineConfiguration.LogLevel"/>); otherwise null. Detail made later, when zooming in, is
        /// added to it.
        /// </summary>
        public Diagnostics.GenerationLog Log { get; internal set; }

        // Makes this world's log the engine's current one until disposed (once generation is over the engine may have
        // moved on to another world), within a phase if phase gives one a name
        private IDisposable UseLog(Func<Diagnostics.GenerationLog, string> phase)
        {
            if (Log == null || SimEngine == null || (SimEngine.Log == Log && phase == null)) return null;
            return new LogScope(this, phase(Log));
        }

        private sealed class LogScope : IDisposable
        {
            private readonly SimEngine engine;
            private readonly Diagnostics.GenerationLog saved;
            private readonly IDisposable phase;
            public LogScope(World world, string phaseName)
            {
                engine = world.SimEngine;
                saved = engine.Log;
                engine.Log = world.Log;
                if (phaseName != null) phase = world.Log.Phase(phaseName);
            }
            public void Dispose()
            {
                phase?.Dispose();
                engine.Log = saved;
            }
        }

        /// <summary>
        /// Divides regions into subregions when they are first asked for. Set by generators that support subregions; null
        /// for those that don't.
        /// </summary>
        internal Generators.SubregionPlanner SubregionPlanner { get; set; }

        /// <summary>Whether this world's regions can be divided into subregions.</summary>
        public bool HasSubregions { get { return SubregionPlanner != null; } }

        /// <summary>
        /// A region's subregions, working them out (and making the 100 km blocks they are made of) if this is the first time
        /// they are asked for. Empty for worlds without subregions. The same seed always gives the same subregions.
        /// </summary>
        public IReadOnlyList<Subregion> SubregionsOf(Region region)
        {
            if (region == null) throw new ArgumentNullException("region");
            if (region.Subregions == null && SubregionPlanner != null)
                using (UseLog(log => log.Wants(Diagnostics.LogLevel.Decisions) ? "Subregions of " + region.Name : null))
                    SubregionPlanner.Divide(region);
            return region.Subregions ?? (IReadOnlyList<Subregion>)Array.Empty<Subregion>();
        }

        /// <summary>
        /// The subregion a block lies in: for land blocks 100 km across or smaller, working out its region's subregions if
        /// need be. Null for water, top-level blocks and worlds without subregions.
        /// </summary>
        public Subregion SubregionAt(WorldBlock block)
        {
            if (block == null) throw new ArgumentNullException("block");
            WorldBlockStatus status = block.Status;
            if (status.Subregion != null || SubregionPlanner == null) return status.Subregion;
            if (block.Depth < 2 || status.Region == null || status.WaterStatus == WorldBlockWaterStatus.Water) return null;
            SubregionsOf(status.Region);
            return status.Subregion;
        }

        /// <summary>
        /// The seed of the engine's random number generator when this world was made. Set by SimEngine. Things worked out
        /// later, such as flora, are seeded from it so they come out the same every time.
        /// </summary>
        public int Seed { get; internal set; }

        private readonly Dictionary<Continent, Flora.ContinentFlora> flora = new Dictionary<Continent, Flora.ContinentFlora>();

        /// <summary>
        /// A continent's plants, building them if this is the first time they are asked for (which works out the
        /// subregions of all its regions). The same seed always gives the same flora.
        /// </summary>
        public Flora.ContinentFlora FloraOf(Continent continent)
        {
            if (continent == null) throw new ArgumentNullException("continent");
            if (continent.World != this) throw new ArgumentException("That continent belongs to another world.", "continent");
            if (flora.TryGetValue(continent, out Flora.ContinentFlora built)) return built;
            using (UseLog(log => log.Wants(Diagnostics.LogLevel.Decisions) ? "Flora of " + continent.Name : null))
            {
                int index = Continents.IndexOf(continent);
                built = Flora.FloraGenerator.Build(this, continent, SimEngine.SimData.Flora, Flora.ContinentFlora.Mix(Seed, 0xF10A, index));
                flora[continent] = built;
                Diagnostics.GenerationLog log = SimEngine?.Log;
                if (log != null && log.Wants(Diagnostics.LogLevel.Decisions))
                    log.Add("create", "flora", "Made the flora of " + continent.Name + ": " + built.Families.Count + " families, "
                        + built.Genera.Count + " genera, " + built.Species.Count + " species.")
                        .With("continent", continent.Name)
                        .With("families", built.Families.Count)
                        .With("genera", built.Genera.Count)
                        .With("species", built.Species.Count);
            }
            return built;
        }

        /// <summary>Whether a continent's flora has been built yet (see <see cref="FloraOf"/>), which can take a moment.</summary>
        public bool HasFlora(Continent continent)
        {
            return continent != null && flora.ContainsKey(continent);
        }

        /// <summary>The continent whose land a block is, or null for water and blocks outside any region.</summary>
        public Continent ContinentAt(WorldBlock block)
        {
            if (block == null) throw new ArgumentNullException("block");
            return block.Status.Region?.Continent ?? (block.Status.WaterStatus == WorldBlockWaterStatus.Water ? null : block.Status.Continent);
        }

        /// <summary>
        /// The notable plants of a 100 m block (see <see cref="Flora.FloraSurveyor"/>), or null for water and blocks
        /// outside any continent.
        /// </summary>
        /// <exception cref="ArgumentException">The block is larger than 100 m</exception>
        public Flora.FloraSurvey SurveyFlora(WorldBlock block)
        {
            if (block == null) throw new ArgumentNullException("block");
            Continent continent = ContinentAt(block);
            if (continent == null) return null;
            return Flora.FloraSurveyor.Survey(FloraOf(continent), block);
        }

        /// <summary>
        /// The species most typical of a block of any size, most abundant first, at most <paramref name="count"/>. Empty for
        /// water and blocks outside any continent.
        /// </summary>
        public IReadOnlyList<Flora.FloraPresence> CharacteristicFlora(WorldBlock block, int count = 12)
        {
            if (block == null) throw new ArgumentNullException("block");
            Continent continent = ContinentAt(block);
            if (continent == null) return Array.Empty<Flora.FloraPresence>();
            return FloraOf(continent).Characteristic(block, count);
        }

        /// <summary>
        /// The features covering each of a block's children (as <see cref="FeaturesAt"/> gives them), worked out together,
        /// which is much quicker than one by one. The block must have children.
        /// </summary>
        public IReadOnlyList<Features.GeographicFeature>[,] FeaturesAtChildren(WorldBlock block)
        {
            if (block?.ChildBlocks == null) throw new ArgumentException("The block has no children.", "block");
            int width = block.ChildBlocks.GetLength(0), height = block.ChildBlocks.GetLength(1);
            var result = new IReadOnlyList<Features.GeographicFeature>[width, height];
            if (features.Count == 0)
            {
                for (int i = 0; i < width; i++) for (int j = 0; j < height; j++) result[i, j] = Array.Empty<Features.GeographicFeature>();
                return result;
            }
            if (featureIndex == null) featureIndex = new Features.FeatureIndex(features);
            var lists = featureIndex.AtChildren(block);
            for (int i = 0; i < width; i++) for (int j = 0; j < height; j++) result[i, j] = lists[i, j];
            return result;
        }

        /// <summary>
        /// Id of the world generator that produced this world (see IWorldGenerator.Id). Set by SimEngine.
        /// </summary>
        public string GeneratorId { get; internal set; }

        /// <summary>
        /// Version of the world generator that produced this world. The seed, GeneratorId and GeneratorVersion together
        /// identify the world. Set by SimEngine.
        /// </summary>
        public string GeneratorVersion { get; internal set; }

        /// <summary>
        /// The generator settings this world was made with (empty if the generator's defaults were used). The seed, generator
        /// Id and Version, and these settings together identify the world. Set by SimEngine.
        /// </summary>
        public IReadOnlyDictionary<string, double> GeneratorSettings { get; internal set; } = new Dictionary<string, double>();

        /// <summary>
        /// How the places in this world were named.
        /// </summary>
        public Lang.LanguageStyle LanguageStyle { get; internal set; }

        /// <summary>
        /// World-wide language, used to name the oceans and the world itself.
        /// </summary>
        public Lang.ILanguage Language;

        /// <summary>
        /// Just does basic initialization. To generate a world, use SimEngine.GenerateWorld
        /// </summary>
        /// <param name="SimEngine">Sim engine</param>
        public World(SimEngine SimEngine)
        {
            this.SimEngine = SimEngine;
            this.WorldEntityType = WorldGen.WorldEntityType.World;
            DisplayInfo = new WorldDisplay.WorldEntityDisplayInfo();
            Oceans = new List<Ocean>();
            Continents = new List<Continent>();
            Language = SimEngine.Language.GetRandomLanguage();
            Name = Language.GetName(Lang.NameKind.World);
        }
    }

    public struct WorldRules
    {
        public int ContinentsMin;
        public int ContinentsMax;
        public double WorldLengthMean;
        public double WorldLengthStdDev;
        public int WorldLengthMin;
        public int WorldLengthMax;
        public double WorldHeightLengthRatio;
        public double SplitBlockMinimumPercentage;
        public double RegionsMean;
        public double RegionsStdDev;
        public int RegionsMin;
        public int RegionsMax;
        public int ZoomScaleLarge;
        public int ZoomScaleSmall;
        public double CoastlineBorderMean;
        public double CoastlineBorderStdDev;
        public double CoastlineBorderMin;
        public double CoastlineBorderMax;
        public int SeasPerContinentMin;
        public int SeasPerContinentMax;
        public double ContinentPerSeaMin;
        public double ContinentPerSeaMax;
        public double ContinentInSeasTotalMin;
        public double ContinentInSeasTotalMax;
        public double MediterraneanSeaProbability;
        public double ContinentCoastErosionMin;
        public double ContinentCoastErosionMax;
    }

    public enum Directions
    {
        North, East, South, West
    }

}
