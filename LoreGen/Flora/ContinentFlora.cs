using System;
using System.Collections.Generic;
using System.Linq;

using LoreGen.Terrains;
using LoreGen.WorldGen;

namespace LoreGen.Flora
{
    /// <summary>
    /// One continent's plants: its families, genera and species, and how abundant each species is at any place on the
    /// continent. Get one from <see cref="World.FloraOf"/>, which builds it the first time it is asked for.
    ///
    /// A species' Abundance A at a place is a log-10 score: it is present in any one hectare with chance 10^(A - 6). It is
    /// the species' base Abundance plus shifts for where it is (its Range), how well the climate suits it, and the
    /// terrain (see <see cref="AbundanceAt"/>).
    /// </summary>
    public sealed class ContinentFlora
    {
        internal ContinentFlora(World world, Continent continent, FloraData data, int seed)
        {
            World = world;
            Continent = continent;
            Data = data;
            Seed = seed;
        }

        /// <summary>The world.</summary>
        public World World { get; }

        /// <summary>The continent these plants belong to.</summary>
        public Continent Continent { get; }

        /// <summary>The data the flora was made from.</summary>
        public FloraData Data { get; }

        /// <summary>Fixed by the world seed and the continent.</summary>
        public int Seed { get; }

        /// <summary>Its families.</summary>
        public IReadOnlyList<FloraFamily> Families { get { return families; } }

        /// <summary>Its genera.</summary>
        public IReadOnlyList<FloraGenus> Genera { get { return genera; } }

        /// <summary>Its species, in the order they were made (see <see cref="FloraSpecies.Index"/>).</summary>
        public IReadOnlyList<FloraSpecies> Species { get { return species; } }

        internal readonly List<FloraFamily> families = new List<FloraFamily>();
        internal readonly List<FloraGenus> genera = new List<FloraGenus>();
        internal readonly List<FloraSpecies> species = new List<FloraSpecies>();

        internal FloraNamer Namer { get; set; }

        private readonly Dictionary<FloraSpecies, Noise.FractalNoise> noises = new Dictionary<FloraSpecies, Noise.FractalNoise>();

        // Each species' own presence noise (see FloraSurveyor), made when first needed
        internal Noise.FractalNoise NoiseFor(FloraSpecies s)
        {
            lock (noises)
            {
                if (!noises.TryGetValue(s, out Noise.FractalNoise noise))
                    noises[s] = noise = new Noise.FractalNoise(new Noise.SimplexNoise(Mix(s.Seed, 0x6E, 0)), FloraSurveyor.NoiseOctaves);
                return noise;
            }
        }

        // ---- Places ------------------------------------------------------------------------------

        /// <summary>
        /// The climate of a block as flora sees it: its own temperature and moisture where the generator models climate,
        /// otherwise the typical climate of its terrain; and its elevation, if known.
        /// </summary>
        public static (double Temperature, double Moisture, double? Elevation) ClimateOf(WorldBlock block)
        {
            WorldBlockStatus s = block.Status;
            Climate climate = s.Terrain?.Climate;
            double t = s.Temperature ?? (climate != null ? (2 * climate.PrimaryClimateType.IdealTemperature + climate.SecondaryClimateType.IdealTemperature) / 3 : 0.5);
            double m = s.Moisture ?? (climate != null ? (2 * climate.PrimaryClimateType.IdealMoisture + climate.SecondaryClimateType.IdealMoisture) / 3 : 0.5);
            return (t, m, s.Elevation);
        }

        /// <summary>Whether a block is land of this continent that plants can grow on.</summary>
        public bool Covers(WorldBlock block)
        {
            if (block == null) return false;
            WorldBlockStatus s = block.Status;
            return s.WaterStatus != WorldBlockWaterStatus.Water && s.Terrain != null && s.Region != null && s.Region.Continent == Continent;
        }

        /// <summary>
        /// A species' shift for being in a region and subregion, from its Range, or null where it cannot be (an endemic
        /// species outside its home). The subregion may be null for blocks larger than 100 km.
        /// </summary>
        public double? RangeShift(FloraSpecies s, Region region, Subregion subregion)
        {
            FloraRules r = Data.Rules;
            switch (s.Range)
            {
                case RangeKind.Widespread:
                    {
                        double shift = r.WidespreadRegionShift * Signed(s.Seed, RegionKey(region), 0x11);
                        if (subregion != null) shift += r.WidespreadSubregionShift * Signed(s.Seed, subregion.Seed, 0x12);
                        return shift;
                    }
                case RangeKind.Regional:
                    {
                        if (!s.HomeRegions.Contains(region)) return r.RegionalAwayShift;
                        double shift = r.RegionalHomeShift;
                        if (subregion != null) shift += r.RegionalSubregionShift * Signed(s.Seed, subregion.Seed, 0x13);
                        return shift;
                    }
                case RangeKind.Local:
                    return AtHome(s, region, subregion) ? r.LocalHomeShift : r.LocalAwayShift;
                default:
                    return AtHome(s, region, subregion) ? r.EndemicHomeShift : (double?)null;
            }
        }

        // A local or endemic species is at home in its home subregions, and, for blocks too large to have a subregion, in
        // any region that holds one of them
        private static bool AtHome(FloraSpecies s, Region region, Subregion subregion)
        {
            if (subregion != null) return s.HomeSubregions.Contains(subregion);
            return s.HomeSubregions.Any(h => h.Region == region);
        }

        /// <summary>
        /// A species' Abundance at a block of this continent, or null if it cannot grow there: the terrain excludes its
        /// type, the climate is outside its tolerance, it is above its highest elevation, or it is endemic elsewhere.
        /// This is before the per-hectare richness shift a survey adds (see <see cref="FloraSurveyor"/>).
        /// </summary>
        public double? AbundanceAt(FloraSpecies s, WorldBlock block)
        {
            if (!Covers(block)) return null;
            return AbundanceAt(s, new Place(this, block));
        }

        internal double? AbundanceAt(FloraSpecies s, Place place)
        {
            if (place.Rule == null || !place.Rule.Allows(s.Type)) return null;
            if (s.Type == FloraType.Aquatic && !place.Rule.CoverTargets.ContainsKey(FloraLayer.Water)) return null;
            double? fit = s.ClimateFit(place.Temperature, place.Moisture, place.Elevation, Data.Rules.ClimateFitSteepness);
            if (fit == null) return null;
            double? shift = RangeShift(s, place.Region, place.Subregion);
            if (shift == null) return null;
            return s.BaseAbundance + shift.Value + fit.Value + place.Rule.Modifier(s.Type);
        }

        /// <summary>
        /// The species most typical of a block of any size: those with the highest Abundance there (at the block's own
        /// climate and terrain), most abundant first, at most <paramref name="count"/>. Empty for water and other
        /// continents' land.
        /// </summary>
        public IReadOnlyList<FloraPresence> Characteristic(WorldBlock block, int count)
        {
            if (!Covers(block) || count <= 0) return Array.Empty<FloraPresence>();
            var place = new Place(this, block);
            long hectares = Math.Max(1L, (long)block.TrueWidth * block.TrueHeight);
            return species.Select(s => (s, a: AbundanceAt(s, place)))
                .Where(x => x.a.HasValue && x.a.Value > 0)
                .OrderByDescending(x => x.a.Value).ThenBy(x => x.s.Index)
                .Take(count)
                .Select(x => new FloraPresence(x.s, x.a.Value, Data.BandName(x.a.Value), CommonName(x.s, place.Region),
                    Math.Min(1.0, Math.Pow(10, x.a.Value - 6)) * hectares))
                .ToList();
        }

        private readonly Dictionary<object, IReadOnlyList<FloraPresence>> areaCache = new Dictionary<object, IReadOnlyList<FloraPresence>>();

        /// <summary>
        /// Every species found across the whole continent, most abundant first (see <see cref="AcrossBlocks"/>), worked out
        /// from its 100 km land blocks.
        /// </summary>
        public IReadOnlyList<FloraPresence> AcrossContinent()
        {
            return Cached(Continent, () => AcrossBlocks(Continent.Regions.SelectMany(LandBlocks), null));
        }

        /// <summary>Every species found across a region of this continent, most abundant first.</summary>
        public IReadOnlyList<FloraPresence> AcrossRegion(Region region)
        {
            if (region == null) throw new ArgumentNullException("region");
            if (region.Continent != Continent) throw new ArgumentException("That region is on another continent.", "region");
            return Cached(region, () => AcrossBlocks(LandBlocks(region), region));
        }

        /// <summary>Every species found across a subregion of this continent, most abundant first.</summary>
        public IReadOnlyList<FloraPresence> AcrossSubregion(Subregion subregion)
        {
            if (subregion == null) throw new ArgumentNullException("subregion");
            if (subregion.Region.Continent != Continent) throw new ArgumentException("That subregion is on another continent.", "subregion");
            return Cached(subregion, () => AcrossBlocks(subregion.Blocks, subregion.Region));
        }

        /// <summary>
        /// Every species found across some blocks of this continent, most abundant first. A species' Abundance across them
        /// is 6 + log10 of its mean chance of being in a hectare, so a species dominant in a tenth of the area and absent
        /// elsewhere counts as Abundant; its expected hectares add up over the blocks. Names are those of
        /// <paramref name="region"/>, or continent-wide where it is null. Blocks of water or other continents are skipped.
        /// </summary>
        public IReadOnlyList<FloraPresence> AcrossBlocks(IEnumerable<WorldBlock> blocks, Region region)
        {
            if (blocks == null) throw new ArgumentNullException("blocks");
            var places = blocks.Where(Covers).Select(b => new Place(this, b)).ToList();
            double total = places.Sum(p => (double)p.Block.TrueWidth * p.Block.TrueHeight);
            if (total <= 0) return Array.Empty<FloraPresence>();
            var result = new List<FloraPresence>();
            foreach (FloraSpecies s in species)
            {
                double expected = 0;
                foreach (Place place in places)
                {
                    double? a = AbundanceAt(s, place);
                    if (a.HasValue) expected += Math.Min(1, Math.Pow(10, a.Value - 6)) * place.Block.TrueWidth * place.Block.TrueHeight;
                }
                if (expected <= 0) continue;
                double abundance = 6 + Math.Log10(expected / total);
                if (abundance <= 0) continue;
                result.Add(new FloraPresence(s, abundance, Data.BandName(abundance), CommonName(s, region), expected));
            }
            return result.OrderByDescending(p => p.Abundance).ThenBy(p => p.Species.Index).ToList();
        }

        // A region's 100 km land blocks (its subregions'), or its own blocks in worlds without subregions
        private IEnumerable<WorldBlock> LandBlocks(Region region)
        {
            if (World.HasSubregions) return World.SubregionsOf(region).SelectMany(s => s.Blocks);
            return region.RegionArea.Blocks();
        }

        private IReadOnlyList<FloraPresence> Cached(object key, Func<IReadOnlyList<FloraPresence>> make)
        {
            lock (areaCache)
            {
                if (!areaCache.TryGetValue(key, out var list)) areaCache[key] = list = make();
                return list;
            }
        }

        /// <summary>
        /// A species' common name in a region (its genus' name there, with the species' qualifier), for example
        /// "Pale Silverbark". Genera are mostly called the same across the continent, but some have their own name in
        /// some regions.
        /// </summary>
        public string CommonName(FloraSpecies s, Region region)
        {
            string genus = Namer != null ? Namer.GenusCommonName(s.Genus, region) : s.Genus.CommonName;
            return s.Qualifier == null ? genus : s.Qualifier + " " + genus;
        }

        // ---- Seeds --------------------------------------------------------------------------------

        // Regions have no seed of their own: their place in the continent's list is fixed by the world seed
        internal int RegionKey(Region region)
        {
            return region == null ? -1 : Continent.Regions.IndexOf(region);
        }

        internal static int Mix(int a, int b, int c = 0)
        {
            unchecked
            {
                uint h = (uint)a * 0x9E3779B1u;
                h ^= (uint)b + 0x7F4A7C15u + (h << 6) + (h >> 2);
                h ^= (uint)c + 0x85EBCA6Bu + (h << 6) + (h >> 2);
                h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
                return (int)h;
            }
        }

        // A number from -1 to 1 fixed by the inputs
        internal static double Signed(int a, int b, int c)
        {
            return 2 * Unit(a, b, c) - 1;
        }

        // A number from 0 to 1 fixed by the inputs
        internal static double Unit(int a, int b, int c)
        {
            return (uint)Mix(a, b, c) / 4294967296.0;
        }

        /// <summary>A block as flora sees it: its terrain rule, climate, region and subregion.</summary>
        internal readonly struct Place
        {
            public Place(ContinentFlora flora, WorldBlock block)
            {
                Block = block;
                WorldBlockStatus s = block.Status;
                Terrain = s.Terrain;
                Rule = flora.Data.RuleFor(s.Terrain?.TerrainType);
                var climate = ClimateOf(block);
                Temperature = climate.Temperature;
                Moisture = climate.Moisture;
                Elevation = climate.Elevation;
                Region = s.Region;
                Subregion = block.Depth >= 2 ? flora.World.SubregionAt(block) : null;
            }

            public WorldBlock Block { get; }
            public Terrain Terrain { get; }
            public TerrainFloraRule Rule { get; }
            public double Temperature { get; }
            public double Moisture { get; }
            public double? Elevation { get; }
            public Region Region { get; }
            public Subregion Subregion { get; }
        }
    }

    /// <summary>
    /// A species at a place: its Abundance there, the band that falls in, its local common name, and how many hectares of
    /// the place it is expected to be in.
    /// </summary>
    public sealed class FloraPresence
    {
        internal FloraPresence(FloraSpecies species, double abundance, string band, string commonName, double expectedHectares)
        {
            Species = species;
            Abundance = abundance;
            Band = band;
            CommonName = commonName;
            ExpectedHectares = expectedHectares;
        }

        /// <summary>The species.</summary>
        public FloraSpecies Species { get; }

        /// <summary>Its Abundance at the place.</summary>
        public double Abundance { get; }

        /// <summary>The band its Abundance falls in, for example "Common".</summary>
        public string Band { get; }

        /// <summary>Its common name in the place's region.</summary>
        public string CommonName { get; }

        /// <summary>How many hectares of the place it is expected to be in.</summary>
        public double ExpectedHectares { get; }
    }
}
